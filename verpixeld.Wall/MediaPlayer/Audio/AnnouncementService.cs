using System.Buffers.Binary;
using System.Diagnostics;
using verpixeld.Services;

namespace verpixeld.MediaPlayer.Audio;

/// <summary>
///     Spoken messages and short sounds over whatever plays. They are mixed into the running sound right before it
///     is sent: music, film or radio gets quiet, goes on underneath and is loud again afterwards, so nothing has to
///     be stopped or started again. When nothing plays, <see cref="ExtensionAudioMixer" /> sends them.
/// </summary>
[LogTag("ANNOUNCE")]
public sealed class AnnouncementService
{
    private const int Rate = 48000;
    private const int MaxSeconds = 180;

    /// <summary>What is left of the sound below.</summary>
    private const float Quiet = 0.12f;

    /// <summary>The sound below needs this long to get quiet, and the message waits for it.</summary>
    internal const int FadeFrames = Rate * 3 / 10;

    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    private sealed record Clip(short[] Pcm, int? Volume);

    private readonly PixToneOutputService _board;
    private readonly ILogger<AnnouncementService> _log;
    private readonly Lock _gate = new();
    private readonly Queue<Clip> _waiting = new();
    private Clip? _now;
    private int _frame;
    private float _below = 1;

    /// <summary>The volume before the first message, and what the message set.</summary>
    private (int Volume, bool Muted, int Set)? _before;

    public AnnouncementService(PixToneOutputService board, ILogger<AnnouncementService> log)
    {
        _board = board;
        _log = log;
        board.Overlay = Mix;
    }

    /// <summary>A message is heard or waits.</summary>
    public bool Active
    {
        get { lock (_gate) return _now != null || _waiting.Count > 0; }
    }

    /// <summary>Loads a message and plays it, after those that wait. Returns its length.</summary>
    /// <param name="url">A sound file, http or https.</param>
    /// <param name="volume">Volume of the audio panels while it is heard; null leaves it as it is.</param>
    /// <param name="ct">Ends the loading.</param>
    public async Task<TimeSpan> PlayAsync(string url, int? volume, CancellationToken ct = default)
    {
        var address = ShowService.Address(url, "http", "https");
        if (!_board.IsSelected) throw new InvalidOperationException("No audio panel plays the sound of this wall.");
        var pcm = await LoadAsync(address, ct);
        Enqueue(pcm, volume);
        var length = TimeSpan.FromSeconds(pcm.Length / 2.0 / Rate);
        _log.LogInformation("{Seconds:0.0} s, volume {Volume}", length.TotalSeconds, volume?.ToString() ?? "as it is");
        return length;
    }

    /// <summary>Ends the message and forgets those that wait.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            if (_now == null) return;
            _waiting.Clear();
            Next();
        }
    }

    /// <param name="pcm">48 kHz stereo.</param>
    /// <param name="volume">As in <see cref="PlayAsync" />.</param>
    internal void Enqueue(short[] pcm, int? volume)
    {
        lock (_gate)
        {
            _waiting.Enqueue(new Clip(pcm, volume is { } v ? Math.Clamp(v, 0, 100) : null));
            if (_now == null) Next();
        }
    }

    /// <summary>The next message, or back to the volume from before.</summary>
    private void Next()
    {
        _frame = -FadeFrames;
        if (_waiting.TryDequeue(out _now))
        {
            if (_now.Volume is not { } volume) return;
            _before = (_before?.Volume ?? _board.Volume, _before?.Muted ?? _board.Muted, volume);
            // It saves and sends; the sound must not wait for that.
            _ = Task.Run(() => _board.SetVolume(volume, false));
        }
        else if (_before is { } before)
        {
            _before = null;
            _ = Task.Run(() =>
            {
                // Somebody turned it meanwhile: that counts.
                if (_board.Volume == before.Set) _board.SetVolume(before.Volume, before.Muted);
            });
        }
    }

    /// <summary>Runs for every packet (7.5 ms) that goes to the audio panels.</summary>
    internal void Mix(Span<byte> pcm)
    {
        const float step = 1f / FadeFrames;
        lock (_gate)
        {
            if (_now == null && _below >= 1) return;
            for (var at = 0; at + 4 <= pcm.Length; at += 4)
            {
                _below = _now != null ? Math.Max(Quiet, _below - step) : Math.Min(1, _below + step);
                Add(pcm[at..], 0);
                Add(pcm[(at + 2)..], 1);
                if (_now != null && ++_frame * 2 >= _now.Pcm.Length) Next();
            }
        }
    }

    private void Add(Span<byte> sample, int side)
    {
        var sum = BinaryPrimitives.ReadInt16LittleEndian(sample) * _below;
        if (_now != null && _frame >= 0) sum += _now.Pcm[_frame * 2 + side];
        BinaryPrimitives.WriteInt16LittleEndian(sample, (short)Math.Clamp(sum, short.MinValue, short.MaxValue));
    }

    private static async Task<short[]> LoadAsync(string url, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(LoadTimeout);
        var start = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "http,https,tcp,tls,crypto",
                     "-i", url, "-vn", "-t", $"{MaxSeconds}", "-ac", "2", "-ar", $"{Rate}", "-f", "s16le", "pipe:1"
                 })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg did not start.");
        try
        {
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            using var sound = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(sound, limit.Token);
            await process.WaitForExitAsync(limit.Token);
            var pcm = new short[sound.Length / 4 * 2];
            Buffer.BlockCopy(sound.GetBuffer(), 0, pcm, 0, pcm.Length * 2);
            if (pcm.Length > 0) return pcm;
            var lines = (await errors).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            throw new InvalidOperationException($"Nothing to hear: {FfmpegFrameStreamer.Masked(lines.LastOrDefault() ?? "no sound in it")}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The message could not be loaded in time.");
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
        }
    }
}
