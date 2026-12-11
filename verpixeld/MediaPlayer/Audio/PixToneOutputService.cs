using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkiaSharp;
using verpixeld.Configuration;
using PixTone;

namespace verpixeld.MediaPlayer.Audio;

/// <summary>
///     The audio panels (<see cref="AudioPanel" />): every enabled one gets the play state, lists, title,
///     cover, clock and wall picture, and its keys control verpixeld; the ones marked for audio play the
///     sound, all from one schedule. FFmpeg stays here; packets go out through <see cref="PixToneSender"/>.
/// </summary>
[LogTag("PIXTONE")]
public sealed class PixToneOutputService
{
    private readonly ILogger<PixToneOutputService> _log;

    private readonly object _gate = new();
    private TaskCompletionSource _audioStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private PixToneSender? _liveSender;
    private List<AudioAnnouncement> _seen = [];

    /// <summary>The panels with their connection state. Replaced as a whole on every change.</summary>
    private volatile PanelLink[] _links = [];

    public bool WallPreview { get; private set; }
    public int PreviewFps { get; private set; } = 20;
    public bool PreviewFill { get; private set; }

    private readonly object _snapGate = new();
    private readonly byte[] _encode = new byte[PixToneProtocol.PreviewWidthMax * PixToneProtocol.PreviewHeightMax * 2];
    private readonly Dictionary<int, Snapshot> _snaps = new();

    /// <summary>Released when a new wall picture is ready, so the feed sends it at once.</summary>
    private readonly SemaphoreSlim _frameReady = new(0, 1);

    // The wall in its real size for JPEG panels: copied on the render thread, encoded on the feed's.
    private byte[] _jpegPixels = [];
    private int _jpegW, _jpegH, _jpegSerial, _jpegEncodedSerial;
    private byte[]? _jpeg;
    private int _jpegOutW, _jpegOutH;

    /// <summary>JPEG quality for the wall picture; the walls are small, so this stays well under 30 KB.</summary>
    private const int JpegQuality = 75;

    /// <summary>Wider walls are scaled down to this for JPEG panels (no panel shows more).</summary>
    private const int JpegMaxWidth = 1280;
    private long _lastNote;

    /// <summary>The wall picture at one width, for the panels that want that width.</summary>
    private sealed class Snapshot
    {
        public readonly byte[] Data = new byte[PixToneProtocol.PreviewWidthMax * PixToneProtocol.PreviewHeightMax * 2];
        public int Serial, Y, Rows, W, H;
    }

    /// <summary>One panel and its sockets. The settings part is replaced, never changed in place.</summary>
    private sealed class PanelLink(AudioPanel panel)
    {
        public AudioPanel Panel = panel;
        public string Host => Panel.Host;
        public PixToneSender? Sender;
        public PixToneSender? PicSender;
        public int PicPort = PixToneProtocol.Port;

        /// <summary>The picture port the board reported ("pic" in /status); 7779 until it answered.</summary>
        public int WantPicPort = PixToneProtocol.Port;
        public DateTime NextStatus = DateTime.MinValue;
        public DateTime LastSeen = DateTime.MinValue;
        public int LastUptime = -1;
        public int SentSerial;
        public int SentJpegSerial;

        /// <summary>The board takes JPEG wall pictures ("jpg":1 in /status).</summary>
        public bool Jpeg;

        /// <summary>
        ///     "screen" in /status: 2 a full panel, 1 a small text screen, 0 none (a speaker). Only full panels get
        ///     pictures and covers (they would only cost air time over Wi-Fi); lists also go to small screens.
        /// </summary>
        public int Screen = 2;

        public bool FullScreen => Screen >= 2;

        /// <summary>"wall":1 in /status: the panel shows the live wall now and wants it even while audio plays.</summary>
        public bool ShowsWall;

        /// <summary>The board wants each audio packet twice ("dup":1 in /status, Wi-Fi boards).</summary>
        public bool Redundant;

        /// <summary>How much later the copy goes ("dupms"); set on the board's web page.</summary>
        public int RedundantDelayMs = PixToneSender.RedundancyDefaultMs;
        /// <summary>The board's own latency ("lat" in /status), 0 while unknown.</summary>
        public int LatencyMs;
        public string Name = "";
        public string Version = "";
        public string Board = "";
        public string Link = "";
        public int Rssi;
        public int WebPort = PixToneProtocol.WebPort;

        /// <summary>What the board is, from /status: see <see cref="AudioPanelStatus" />.</summary>
        public string Type =>
            Screen < 2 ? "speaker"
            : Board == "p4" ? "p4"
            : Board == "linux" ? "reterminal"
            : Version.StartsWith("28-", StringComparison.Ordinal) ? "rp28"
            : Version.StartsWith("35-", StringComparison.Ordinal) ? "rp35"
            : "panel";

        /// <summary>The RGB565 picture width in use: the setting, or what fits the board.</summary>
        public int Width => Panel.PreviewWidth > 0 ? AudioPanel.NormalizeWidth(Panel.PreviewWidth)
            : Type == "rp28" ? 160 : 480;
        public (int Volume, bool Muted)? Reported;
        /// <summary>
        ///     Any packet the board sent to our socket (its feedback ten times a second, keys, the spectrum). A Wi-Fi
        ///     board can be slow to answer /status (one connection at a time, lost packets) while its sound plays on:
        ///     these say it is there, so it does not flicker between online and offline.
        /// </summary>
        public DateTime LastHeard = DateTime.MinValue;

        public DateTime LastAlive => LastSeen > LastHeard ? LastSeen : LastHeard;
        public bool Online => DateTime.UtcNow - LastAlive < TimeSpan.FromSeconds(5);

        public void Close()
        {
            Sender?.Dispose();
            Sender = null;
            PicSender?.Dispose();
            PicSender = null;
        }
    }

    public PixToneOutputService(ILogger<PixToneOutputService> log)
    {
        _log = log;
        Load();
        _ = Task.Run(FeedPanels);
        _ = Task.Run(WatchPanels);
    }

    /// <summary>Raised when a board's own volume or mute (panel, board web page) changed.</summary>
    public event Action? VolumeChanged;

    /// <summary>What the host is playing, for the panel's transport row (<c>VPLY</c>). Set by the media player.</summary>
    public Func<PanelPlayInfo>? PlayStateSource { get; set; }

    /// <summary>
    ///     A button on a panel (<c>VKEY</c>): key, argument, list generation.
    ///     Repeats of one press are already dropped.
    /// </summary>
    public event Action<PanelKey, ushort, byte>? PanelKeyPressed;

    /// <summary>The panel lists (<c>VLST</c>), asked for about once a second and sent to every panel.</summary>
    public Func<IEnumerable<byte[]>>? PanelPackets { get; set; }

    /// <summary>The alert datagram (<c>VALR</c>) for full panels, asked for about once a second.</summary>
    public Func<byte[]?>? PanelAlert { get; set; }

    /// <summary>The settings datagram (<c>VSET</c>) for a panel that does or does not dim with the wall.</summary>
    public Func<bool, byte[]>? PanelSettings { get; set; }

    private volatile bool _panelKick;

    /// <summary>True while the wall picture should not go to the panels (music, radio).</summary>
    public Func<bool>? SuppressPreview { get; set; }

    /// <summary>The main audio board answered its /status poll within the last few seconds.</summary>
    public bool BoardOnline => Primary?.Online == true;

    // What the panels should be showing. A panel that restarts has forgotten both, so they go
    // out again when its uptime drops or it comes back after being unreachable.
    private string? _shownTitle;
    private byte[]? _shownCover;
    private DateTime _nextTitle = DateTime.MinValue;

    private float[]? _bands;
    private DateTime _bandsAt = DateTime.MinValue;

    /// <summary>A board's spectrum (0–1, low to high), when it came within the last half second.</summary>
    public float[]? LatestBands
    {
        get
        {
            var b = _bands;
            return b != null && DateTime.UtcNow - _bandsAt < TimeSpan.FromMilliseconds(500) ? b : null;
        }
    }

    /// <summary>Send the play state and the panel datagrams on the next pass, not in a second.</summary>
    public void KickPanel() => _panelKick = true;

    public readonly record struct PanelPlayInfo(PlayState State, PlayFlags Flags, TimeSpan Position, TimeSpan Duration);

    private DateTime _localVolumeAt = DateTime.MinValue;

    /// <summary>The main audio board: the first panel that plays the sound.</summary>
    private PanelLink? Primary => _links.FirstOrDefault(l => l.Panel is { Enabled: true, Audio: true });

    /// <summary>The sound goes to at least one panel.</summary>
    public bool IsSelected => Primary != null;

    /// <summary>What the main audio board reports as its latency (ms), 0 while unknown.</summary>
    public int DeviceLatencyMs => Primary?.LatencyMs ?? 0;

    /// <summary>Address of the main audio board, or "".</summary>
    public string Host => Primary?.Host ?? "";

    /// <summary>Addresses of all panels that play the sound, the main board first.</summary>
    public IReadOnlyList<string> AudioHosts =>
        _links.Where(l => l.Panel is { Enabled: true, Audio: true }).Select(l => l.Host).ToList();

    public int Volume { get; private set; } = 70;
    public bool Muted { get; private set; }

    public IReadOnlyList<AudioAnnouncement> Seen
    {
        get { lock (_gate) return _seen.ToList(); }
    }

    public IReadOnlyList<AudioPanelStatus> Panels
    {
        get
        {
            var primary = Primary;
            var now = DateTime.UtcNow;
            return _links.Select(l => new AudioPanelStatus(l.Host, l.Panel.Enabled, l.Panel.Audio,
                l.Panel.PreviewWidth, l.Panel.FollowsWall, l.Online,
                string.IsNullOrWhiteSpace(l.Name) ? l.Panel.Name : l.Name, l.Version,
                ReferenceEquals(l, primary), l.Type, l.Screen, l.Jpeg, l.Width, l.Link, l.Rssi, l.LastUptime,
                l.LatencyMs, l.WebPort,
                l.LastAlive == DateTime.MinValue ? null : (int)Math.Min(int.MaxValue, (now - l.LastAlive).TotalSeconds)))
                .ToList();
        }
    }

    /// <summary>
    ///     A sender for the sound: to the main board, mirrored to every other audio panel. Null when no
    ///     panel plays the sound. The caller disposes it.
    /// </summary>
    public PixToneSender? CreateAudioSender()
    {
        var hosts = AudioHosts;
        if (hosts.Count == 0) return null;
        var sender = new PixToneSender(hosts[0]);
        foreach (var other in hosts.Skip(1)) sender.AddMirror(other);
        // Boards on Wi-Fi that asked for it get each packet a second time, a little later.
        foreach (var host in hosts)
            if (_links.FirstOrDefault(l => l.Host == host) is { Redundant: true } link)
                sender.SetRedundant(host, link.RedundantDelayMs);
        return sender;
    }

    private static string CheckHost(string host)
    {
        host = (host ?? "").Trim();
        if (!System.Net.IPAddress.TryParse(host, out var ip) ||
            ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new ArgumentException("IPv4 address required");
        return host;
    }

    /// <summary>Changes the panel list under the lock, then saves it and lets the panels know.</summary>
    private void Mutate(Func<List<PanelLink>, bool> change)
    {
        bool changed;
        lock (_gate)
        {
            var list = _links.ToList();
            changed = change(list);
            if (changed) _links = list.ToArray();
        }
        if (!changed) return;
        Save();
        KickPanel();
    }

    /// <summary>The audio output selector: this panel plays the sound, the others stop playing it.</summary>
    public void Select(string host)
    {
        host = CheckHost(host);
        Mutate(list =>
        {
            if (list.All(l => l.Host != host)) list.Add(new PanelLink(new AudioPanel { Host = host }));
            for (var i = 0; i < list.Count; i++)
            {
                var p = list[i].Panel.Copy();
                var mine = list[i].Host == host;
                p.Audio = mine;
                if (mine) p.Enabled = true;
                list[i].Panel = p;
            }
            // The chosen board leads: volume and spectrum come from it.
            var chosen = list.First(l => l.Host == host);
            list.Remove(chosen);
            list.Insert(0, chosen);
            return true;
        });
        _log.LogInformation("Sound to {Host}", host);
    }

    /// <summary>Another output took over: no panel plays the sound. The panels stay remotes.</summary>
    public void Deselect()
    {
        Mutate(list =>
        {
            var any = false;
            foreach (var link in list.Where(l => l.Panel.Audio))
            {
                var p = link.Panel.Copy();
                p.Audio = false;
                link.Panel = p;
                any = true;
            }
            return any;
        });
    }

    /// <summary>Adds a panel (enabled, without sound). Known panels stay as they are.</summary>
    public void AddPanel(string host)
    {
        host = CheckHost(host);
        Mutate(list =>
        {
            if (list.Any(l => l.Host == host)) return false;
            list.Add(new PanelLink(new AudioPanel { Host = host }));
            return true;
        });
        _log.LogInformation("Panel {Host} added", host);
    }

    public bool RemovePanel(string host)
    {
        PanelLink? gone = null;
        Mutate(list =>
        {
            gone = list.FirstOrDefault(l => l.Host == host);
            return gone != null && list.Remove(gone);
        });
        if (gone == null) return false;
        _log.LogInformation("Panel {Host} removed", host);
        return true;
    }

    /// <summary>Changes one panel's settings; null leaves a value as it is.</summary>
    public bool UpdatePanel(string host, bool? enabled = null, bool? audio = null, int? previewWidth = null,
        bool? followsWall = null)
    {
        var found = false;
        Mutate(list =>
        {
            var link = list.FirstOrDefault(l => l.Host == host);
            if (link == null) return false;
            found = true;
            var p = link.Panel.Copy();
            if (enabled.HasValue) p.Enabled = enabled.Value;
            if (audio.HasValue) p.Audio = audio.Value;
            // Sound needs the panel; switching it off stops the sound there too.
            if (audio == true) p.Enabled = true;
            if (enabled == false) p.Audio = false;
            if (previewWidth.HasValue) p.PreviewWidth = AudioPanel.NormalizeSetting(previewWidth.Value);
            if (followsWall.HasValue) p.FollowsWall = followsWall.Value;
            link.Panel = p;
            return true;
        });
        if (found)
            _log.LogInformation("Panel {Host}: {State}", host, Describe(_links.First(l => l.Host == host).Panel));
        return found;
    }

    private static string Describe(AudioPanel p) =>
        $"{(p.Enabled ? "on" : "off")}{(p.Audio ? ", sound" : "")}, width {(p.PreviewWidth > 0 ? p.PreviewWidth : "auto")}{(p.FollowsWall ? ", dims with the wall" : "")}";

    public void SetVolume(int volumePercent, bool? mute = null)
    {
        Volume = Math.Clamp(volumePercent, 0, 100);
        if (mute.HasValue) Muted = mute.Value;
        _localVolumeAt = DateTime.UtcNow;
        Save();
        PushVolume();
    }

    public void ToggleMute()
    {
        Muted = !Muted;
        _localVolumeAt = DateTime.UtcNow;
        Save();
        PushVolume();
    }

    public async Task<IReadOnlyList<AudioAnnouncement>> ScanAsync(CancellationToken ct = default)
    {
        var found = await AudioDiscovery.ScanAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        lock (_gate) _seen = found.ToList();
        foreach (var link in _links)
        {
            var known = await AudioDiscovery.QueryStatusAsync(link.Host, ct: ct).ConfigureAwait(false);
            if (known == null) continue;
            lock (_gate)
            {
                _seen.RemoveAll(b => b.Host == known.Host);
                _seen.Insert(0, known);
            }
        }
        return Seen;
    }

    /// <summary>
    ///     Starts FFmpeg writing 48 kHz stereo s16le to stdout and pumps it to the audio panels.
    ///     The returned process is the caller's to kill; closing it ends the pump.
    /// </summary>
    public Process? StartDecoder(string argsBeforePcm, string? title, CancellationToken ct)
    {
        var sender = CreateAudioSender();
        if (sender == null) return null;
        title = PanelTitle.Clean(title);
        var args = argsBeforePcm.Trim() + " -c:a pcm_s16le -ar 48000 -ac 2 -f s16le pipe:1";
        var psi = new ProcessStartInfo("ffmpeg", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // Remember the title: the 15 s repeat and the restart resend use _shownTitle, and a stale
        // one (the previous film) would overwrite what this decoder just sent.
        if (!string.IsNullOrWhiteSpace(title))
        {
            _shownTitle = title;
            _nextTitle = DateTime.UtcNow.AddSeconds(15);
            // the sound's sender tells the audio boards; every other panel (e.g. a touch panel) at once too,
            // not only with the 15 s repeat
            var audio = AudioHosts.ToHashSet();
            foreach (var l in _links.Where(l => l.Panel.Enabled && !audio.Contains(l.Host))) SendTitle(l.Host, title);
        }
        _audioStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = _audioStarted;
        var proc = Process.Start(psi);
        if (proc == null)
        {
            sender.Dispose();
            return null;
        }

        var hosts = string.Join(", ", AudioHosts);
        var stdout = proc.StandardOutput.BaseStream;
        var stderr = proc.StandardError;
        _ = Task.Run(async () =>
        {
            try
            {
                while (await stderr.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    if (line.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Failed", StringComparison.OrdinalIgnoreCase))
                        _log.LogInformation("{Line}", line);
                }
            }
            catch { /* process gone */ }
        }, ct);
        _ = Task.Run(async () =>
        {
            _liveSender = sender;
            IsStreaming = true;
            try
            {
                if (!string.IsNullOrWhiteSpace(title)) sender.SetTitle(title);
                await sender.PumpAsync(stdout, ct, () => started.TrySetResult()).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _log.LogWarning("{Message}", ex.Message); }
            finally
            {
                IsStreaming = false;
                if (ReferenceEquals(_liveSender, sender)) _liveSender = null;
                sender.Dispose();
            }
        }, ct);
        _log.LogInformation("streaming to {Hosts}:{Port}", hosts, PixToneProtocol.Port);
        return proc;
    }

    /// <summary>True while a decoder is open, including while it is paused.</summary>
    public bool IsStreaming { get; private set; }

    /// <summary>True while a movie is actually feeding the board. A paused movie does not count.</summary>
    public bool BlocksExtensions => IsStreaming && _liveSender?.IsPaused != true;

    public void PauseClock() => _liveSender?.PauseClock();

    public void ResumeClock() => _liveSender?.ResumeClock();

    /// <summary>Completes when the first PCM packet has been handed to the board.</summary>
    public async Task WaitForAudioStartAsync(TimeSpan timeout, CancellationToken ct)
    {
        var started = _audioStarted.Task;
        await Task.WhenAny(started, Task.Delay(timeout, ct)).ConfigureAwait(false);
    }

    /// <summary>
    ///     Polls every panel's /status once a second: online state, restarts (title and cover go out again),
    ///     and the volume set on an audio panel itself, which verpixeld then shows and passes on to the other
    ///     audio panels. Volume read-back waits 2 s after a change from here, so a VVOL in flight is not undone.
    /// </summary>
    private async Task WatchPanels()
    {
        while (true)
        {
            await Task.Delay(1000).ConfigureAwait(false);
            try
            {
                var links = _links.Where(l => l.Panel.Enabled).ToArray();
                if (links.Length == 0) continue;
                var boards = await Task.WhenAll(links.Select(l => AudioDiscovery.QueryStatusAsync(l.Host)))
                    .ConfigureAwait(false);
                for (var i = 0; i < links.Length; i++)
                    if (boards[i] != null)
                        NoteStatus(links[i], boards[i]!);
                await FollowPanels(links, boards).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogWarning("panel status: {Message}", ex.Message);
            }
        }
    }

    private DateTime _nextSearch = DateTime.MinValue;

    /// <summary>
    ///     Panels that changed their address: a board that answers on the old one but reports another (the
    ///     reTerminal back on LAN while its Wi-Fi is still up) moves to the reported one if it answers there with
    ///     the same name; a panel gone for 15 s is looked for by its name in the subnet, once a minute.
    /// </summary>
    private async Task FollowPanels(PanelLink[] links, AudioAnnouncement?[] boards)
    {
        for (var i = 0; i < links.Length; i++)
        {
            var b = boards[i];
            if (b == null || string.IsNullOrEmpty(b.Name) || b.Host == links[i].Host) continue;
            if (!IsUsable(b.Host) || _links.Any(l => l.Host == b.Host)) continue;
            var there = await AudioDiscovery.QueryStatusAsync(b.Host).ConfigureAwait(false);
            if (there != null && SameName(there.Name, b.Name))
                MovePanel(links[i], b.Host, "it reports that address");
        }

        var lost = links.Where(l => !string.IsNullOrEmpty(l.Panel.Name) &&
                                    DateTime.UtcNow - l.LastAlive > TimeSpan.FromSeconds(15)).ToList();
        if (lost.Count == 0 || DateTime.UtcNow < _nextSearch) return;
        _nextSearch = DateTime.UtcNow.AddMinutes(1);
        var found = await AudioDiscovery.ScanAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        foreach (var link in lost)
        {
            var match = found.FirstOrDefault(f => SameName(f.Name, link.Panel.Name) && f.Host != link.Host &&
                                                  IsUsable(f.Host) && _links.All(l => l.Host != f.Host));
            if (match != null) MovePanel(link, match.Host, "found by its name");
        }
    }

    private static bool SameName(string a, string b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>A LAN address a panel can be reached on (no loopback, no Docker bridge).</summary>
    internal static bool IsUsable(string host) =>
        System.Net.IPAddress.TryParse(host, out var ip) &&
        ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
        !System.Net.IPAddress.IsLoopback(ip) && !host.StartsWith("172.17.", StringComparison.Ordinal);

    private void MovePanel(PanelLink link, string newHost, string why)
    {
        var oldHost = link.Host;
        Mutate(list =>
        {
            var i = list.IndexOf(link);
            if (i < 0 || list.Any(l => l.Host == newHost)) return false;
            var panel = link.Panel.Copy();
            panel.Host = newHost;
            link.Close();
            list[i] = new PanelLink(panel)
            {
                Name = link.Name, Version = link.Version, Board = link.Board, Screen = link.Screen, Jpeg = link.Jpeg
            };
            return true;
        });
        // The sound that plays keeps its sender until the next track; everything else goes to the new address
        // from now on.
        _log.LogInformation("Panel {Name} moved from {Old} to {New} ({Why})", link.Panel.Name, oldHost, newHost, why);
    }

    private void NoteStatus(PanelLink link, AudioAnnouncement board)
    {
        if (!string.IsNullOrWhiteSpace(board.Name) && board.Name != link.Panel.Name)
        {
            // Remember the name (the settings part is replaced, never changed in place).
            var panel = link.Panel.Copy();
            panel.Name = board.Name;
            link.Panel = panel;
            Save();
        }
        var wasAway = link.LastAlive != DateTime.MinValue && DateTime.UtcNow - link.LastAlive > TimeSpan.FromSeconds(5);
        var restarted = link.LastUptime >= 0 && board.Uptime + 3 < link.LastUptime;
        link.LastUptime = board.Uptime;
        link.LastSeen = DateTime.UtcNow;
        link.Name = board.Name;
        link.Version = board.Version;
        link.Jpeg = board.Jpeg;
        link.Screen = board.Screen;
        link.ShowsWall = board.ShowsWall;
        link.Redundant = board.Redundant;
        link.RedundantDelayMs = board.RedundantDelayMs;
        link.LatencyMs = board.LatencyMs;
        link.Board = board.Board;
        link.Link = board.Link;
        link.Rssi = board.Rssi;
        link.WebPort = board.WebPort;
        link.WantPicPort = board.PicturePort > 0 ? board.PicturePort : PixToneProtocol.Port;
        if (restarted || wasAway)
        {
            _log.LogInformation("Panel {Host} {State}: sending title and cover again", link.Host,
                restarted ? "restarted" : "is back");
            _ = Task.Run(() => ResendShownAsync(link));
        }
        // any panel that answers drives the repeat (not only the main board: when that one is slow or away,
        // the others waited minutes for a new title)
        else if (DateTime.UtcNow >= _nextTitle && _shownTitle != null)
        {
            // A lost VTIT costs nothing to repeat; the boards ignore an unchanged title.
            _nextTitle = DateTime.UtcNow.AddSeconds(15);
            foreach (var l in _links.Where(l => l.Panel.Enabled)) SendTitle(l.Host, _shownTitle);
        }

        if (!link.Panel.Audio) return;
        var reported = (Math.Clamp(board.Volume, 0, 100), board.Muted);
        var before = link.Reported;
        link.Reported = reported;
        if (DateTime.UtcNow - _localVolumeAt < TimeSpan.FromSeconds(2)) return;
        if (reported == (Volume, Muted)) return;
        // The main board's volume counts from the start (it was the only board before); another audio
        // panel only when someone turned it there, otherwise it gets verpixeld's volume.
        var turnedThere = before != null && before != reported;
        if (!turnedThere && !(before == null && ReferenceEquals(link, Primary)))
        {
            PushVolume(link.Host);
            return;
        }
        Volume = reported.Item1;
        Muted = reported.Item2;
        Save();
        _log.LogInformation("panel {Host} volume {Vol}{Value}", link.Host, Volume, Muted ? " muted" : "");
        foreach (var other in _links.Where(l => l.Panel is { Enabled: true, Audio: true } && l != link))
            PushVolume(other.Host);
        VolumeChanged?.Invoke();
    }

    private void PushVolume()
    {
        foreach (var host in AudioHosts) PushVolume(host);
    }

    private void PushVolume(string host)
    {
        try
        {
            using var sender = new PixToneSender(host);
            sender.SetVolume(Volume, Muted);
        }
        catch (Exception ex)
        {
            _log.LogWarning("volume: {Message}", ex.Message);
        }
    }

    private void Load()
    {
        var o = AppSettingsStore.Get<PixToneOptions>("PixTone");
        if (string.IsNullOrWhiteSpace(o.Host) && o.Panels is not { Count: > 0 })
            o = AppSettingsStore.Get<PixToneOptions>("Vap1");
        Volume = Math.Clamp(o.Volume, 0, 100);
        Muted = o.Muted;
        WallPreview = o.WallPreview;
        var fps = o.PreviewFps;
        if (fps is 0 or 8 or 10) fps = 20;
        PreviewFps = Math.Clamp(fps, 1, 30);
        PreviewFill = o.PreviewFill;
        _links = PanelsFrom(o).Select(p => new PanelLink(p)).ToArray();
    }

    /// <summary>
    ///     The stored panels. Settings from before the list held one board (Host, Selected, PreviewWidth,
    ///     PanelFollowsWall); that board becomes the first panel, nothing is lost.
    /// </summary>
    internal static List<AudioPanel> PanelsFrom(PixToneOptions o)
    {
        var list = new List<AudioPanel>();
        if (o.Panels is { Count: > 0 })
        {
            foreach (var p in o.Panels)
            {
                if (string.IsNullOrWhiteSpace(p.Host) || !System.Net.IPAddress.TryParse(p.Host.Trim(), out _)) continue;
                if (list.Any(x => x.Host == p.Host.Trim())) continue;
                var copy = p.Copy();
                copy.Host = p.Host.Trim();
                copy.PreviewWidth = AudioPanel.NormalizeSetting(p.PreviewWidth);
                if (!copy.Enabled) copy.Audio = false;
                list.Add(copy);
            }
            return list;
        }
        if (!string.IsNullOrWhiteSpace(o.Host) && System.Net.IPAddress.TryParse(o.Host.Trim(), out _))
            list.Add(new AudioPanel
            {
                Host = o.Host.Trim(),
                Enabled = o.Selected,
                Audio = o.Selected,
                PreviewWidth = AudioPanel.NormalizeSetting(o.PreviewWidth),
                FollowsWall = o.PanelFollowsWall
            });
        return list;
    }

    private void Save()
    {
        // A volume change must never fail because the settings file could not be written.
        try
        {
            var panels = _links.Select(l => l.Panel).ToList();
            AppSettingsStore.Update(root =>
            {
                var section = AppSettingsStore.Section(root, "PixTone");
                // Host and Selected stay for an older verpixeld: the main audio board.
                AppSettingsStore.Set(section, "Host", JsonValue.Create(Host));
                AppSettingsStore.Set(section, "Selected", JsonValue.Create(IsSelected));
                AppSettingsStore.Set(section, "Volume", JsonValue.Create(Volume));
                AppSettingsStore.Set(section, "Muted", JsonValue.Create(Muted));
                AppSettingsStore.Set(section, "WallPreview", JsonValue.Create(WallPreview));
                AppSettingsStore.Set(section, "PreviewFps", JsonValue.Create(PreviewFps));
                AppSettingsStore.Set(section, "PreviewFill", JsonValue.Create(PreviewFill));
                AppSettingsStore.Set(section, "Panels", JsonSerializer.SerializeToNode(panels));
                section.Remove("PreviewWidth");
                section.Remove("PanelFollowsWall");
            });
        }
        catch (Exception ex)
        {
            _log.LogWarning("Could not save the audio board settings: {Message}", ex.Message);
        }
    }

    public void SetWallPreview(bool on)
    {
        WallPreview = on;
        Save();
        _log.LogInformation("Wall preview {State}", on ? "on" : "off");
    }

    public void SetPreviewFps(int fps)
    {
        PreviewFps = Math.Clamp(fps, 1, 30);
        Save();
        _log.LogInformation("preview fps {PreviewFps}", PreviewFps);
    }

    public void SetPreviewFill(bool on)
    {
        PreviewFill = on;
        Save();
        foreach (var link in _links.Where(l => l.Panel.Enabled))
        {
            try
            {
                using var sender = new PixToneSender(link.Host);
                sender.SendControl(PixToneProtocol.FillPacket(PreviewFill));
            }
            catch (Exception ex)
            {
                _log.LogWarning("fill: {Message}", ex.Message);
            }
        }
        _log.LogInformation("Preview fill {State}", on ? "on" : "off");
    }

    public void SetTrackTitle(string? title)
    {
        title = PanelTitle.Clean(title);
        _shownTitle = title;
        _nextTitle = DateTime.UtcNow.AddSeconds(15);
        foreach (var link in _links.Where(l => l.Panel.Enabled)) SendTitle(link.Host, title);
    }

    private void SendTitle(string host, string? title)
    {
        try
        {
            using var sender = new PixToneSender(host);
            sender.SetTitle(title);
        }
        catch (Exception ex)
        {
            _log.LogWarning("title: {Message}", ex.Message);
        }
    }

    /// <summary>After a panel restart: title, cover, volume and the panel data once it is ready.</summary>
    private async Task ResendShownAsync(PanelLink link)
    {
        try
        {
            // The board answers /status before its audio socket has settled; give it a moment.
            await Task.Delay(1500).ConfigureAwait(false);
            if (!_links.Contains(link) || !link.Panel.Enabled) return;
            if (_shownTitle != null) SendTitle(link.Host, _shownTitle);
            var cover = _shownCover;
            if (cover != null && link.FullScreen) SendCover(link.Host, cover);
            if (link.Panel.Audio) PushVolume(link.Host);
            KickPanel();
        }
        catch (Exception ex)
        {
            _log.LogWarning("resend: {Message}", ex.Message);
        }
    }

    /// <summary>
    ///     Called with the composed frame before the wall brightness (the panels dim on their own). Returns
    ///     immediately when the preview is off; sampling follows the selected rate, once per width the
    ///     panels want, and does not touch the panel senders.
    /// </summary>
    public void NoteFrame(SKBitmap bitmap)
    {
        if (!WallPreview) return;
        var links = _links;
        if (!links.Any(l => l.Panel.Enabled)) return;
        var now = Environment.TickCount64;
        // A few ms of slack: frames come every 16.7 ms at 60 fps, and one that lands at 32.9 ms instead of 33
        // would otherwise be skipped for the next at 50 ms, which turns 30 fps into about 20.
        if (now - _lastNote < 1000 / Math.Clamp(PreviewFps, 1, 30) - 4) return;
        var src = bitmap.GetPixels();
        if (src == IntPtr.Zero || bitmap.Width < 2 || bitmap.Height < 2) return;
        _lastNote = now;
        foreach (var width in links.Where(l => l.Panel is { Enabled: true } && l.FullScreen && !l.Jpeg)
                     .Select(l => l.Width).Distinct())
            Downscale(bitmap, src, width);
        if (links.Any(l => l.Panel.Enabled && l.FullScreen && l.Jpeg)) CaptureForJpeg(bitmap, src);
        if (_frameReady.CurrentCount == 0)
        {
            try { _frameReady.Release(); }
            catch (SemaphoreFullException) { /* already signalled */ }
        }
    }

    /// <summary>A copy of the whole wall for the JPEG panels; the feed encodes it once per frame.</summary>
    private void CaptureForJpeg(SKBitmap bitmap, IntPtr src)
    {
        var w = bitmap.Width;
        var h = bitmap.Height;
        var rowBytes = w * 4;
        lock (_snapGate)
        {
            if (_jpegPixels.Length != rowBytes * h) _jpegPixels = new byte[rowBytes * h];
            for (var y = 0; y < h; y++)
                System.Runtime.InteropServices.Marshal.Copy(src + y * bitmap.RowBytes, _jpegPixels, y * rowBytes, rowBytes);
            _jpegW = w;
            _jpegH = h;
            _jpegSerial++;
        }
    }

    /// <summary>The newest wall as JPEG (encoded once per frame for all JPEG panels), or null.</summary>
    private (byte[] Data, int W, int H, int Serial)? EncodeJpeg()
    {
        byte[] pixels;
        int w, h, serial;
        lock (_snapGate)
        {
            if (_jpegSerial == 0) return null;
            if (_jpegSerial == _jpegEncodedSerial && _jpeg != null) return (_jpeg, _jpegOutW, _jpegOutH, _jpegSerial);
            pixels = _jpegPixels;
            w = _jpegW;
            h = _jpegH;
            serial = _jpegSerial;
        }
        try
        {
            // Opaque: the wall has no transparency, and premultiplied pixels with stray alpha would darken.
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using var image = SKImage.FromPixelCopy(info, pixels);
            SKImage source = image;
            SKImage? scaled = null;
            if (w > JpegMaxWidth)
            {
                var sh = Math.Max(1, h * JpegMaxWidth / w);
                using var surface = SKSurface.Create(new SKImageInfo(JpegMaxWidth, sh));
                surface.Canvas.DrawImage(image, new SKRect(0, 0, JpegMaxWidth, sh),
                    new SKSamplingOptions(SKFilterMode.Linear));
                scaled = surface.Snapshot();
                source = scaled;
            }
            using var data = source.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
            var jpeg = data.ToArray();
            var outW = source.Width;
            var outH = source.Height;
            scaled?.Dispose();
            lock (_snapGate)
            {
                _jpeg = jpeg;
                _jpegOutW = outW;
                _jpegOutH = outH;
                _jpegEncodedSerial = serial;
            }
            return (jpeg, outW, outH, serial);
        }
        catch (Exception ex)
        {
            _log.LogDebug("jpeg: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>Sends the newest JPEG wall picture to one panel, if it has not had it yet.</summary>
    private async Task<bool> SendJpegAsync(PanelLink link)
    {
        if (link.PicSender is not { } picSender) return false;
        if (EncodeJpeg() is not { } pic || pic.Serial == link.SentJpegSerial) return false;
        link.SentJpegSerial = pic.Serial;
        var i = 0;
        foreach (var chunk in PixToneProtocol.JpegChunks((byte)pic.Serial, pic.W, pic.H, pic.Data))
        {
            picSender.SendControl(chunk);
            // Two datagrams, then a millisecond: a picture as one burst loses pieces on Wi-Fi (the access
            // point drops what it cannot pass on at once), and one lost piece costs the whole frame.
            if (++i % 2 == 0) await Task.Delay(1).ConfigureAwait(false);
        }
        return true;
    }

    private void Downscale(SKBitmap bitmap, IntPtr src, int width)
    {
        var dw = AudioPanel.NormalizeWidth(width);
        var key = dw;
        var dh = PixToneProtocol.PreviewHeightMax;
        var sw = bitmap.Width;
        var sh = bitmap.Height;
        var stride = bitmap.RowBytes;
        var scale = Math.Min(dw / (float)sw, dh / (float)sh);
        var tw = Math.Max(1, (int)(sw * scale));
        var th = Math.Max(1, (int)(sh * scale));
        if (tw > dw) tw = dw;
        if (th > dh) th = dh;
        // Above 160 the frame is as wide as the picture: a 2:1 wall at 480 is 320×160, and
        // black side bars would be a third of every frame on the wire and on the board's SPI.
        // The 3.5" board centres a narrower frame. The 2.8" board expects exactly 160.
        if (dw > PixToneProtocol.PreviewWidth) dw = Math.Max(2, tw);
        var ox = (dw - tw) / 2;
        var oy = (dh - th) / 2;
        var local = _encode;
        var frameBytes = dw * dh * 2;
        Array.Clear(local, 0, frameBytes);
        for (var y = 0; y < th; y++)
        {
            var sy = y * sh / th;
            for (var x = 0; x < tw; x++)
            {
                var sx = x * sw / tw;
                var o = sy * stride + sx * 4;
                var px = System.Runtime.InteropServices.Marshal.ReadInt32(src, o);
                var b = (byte)px;
                var g = (byte)(px >> 8);
                var r = (byte)(px >> 16);
                var p = (ushort)((r >> 3 << 11) | (g >> 2 << 5) | (b >> 3));
                var i = ((oy + y) * dw + (ox + x)) * 2;
                local[i] = (byte)(p >> 8);
                local[i + 1] = (byte)p;
            }
        }
        lock (_snapGate)
        {
            if (!_snaps.TryGetValue(key, out var snap)) _snaps[key] = snap = new Snapshot();
            Buffer.BlockCopy(local, 0, snap.Data, 0, frameBytes);
            snap.Y = oy;
            snap.Rows = th;
            snap.W = dw;
            snap.H = dh;
            snap.Serial++;
        }
    }

    /// <summary>
    ///     The panel feed: clock, fill, play state, settings and lists to every enabled panel, then each
    ///     panel's wall picture. The lists are built once per pass and go to all panels alike.
    /// </summary>
    private async Task FeedPanels()
    {
        var chunk = new byte[PixToneProtocol.PictureChunkBytesFast];
        var nextClock = DateTime.UtcNow;
        var nextPlay = DateTime.MinValue;
        var lastPlay = default(PanelPlayInfo);
        var open = new List<PanelLink>();
        while (true)
        {
            try
            {
                var links = _links.Where(l => l.Panel.Enabled).ToList();
                foreach (var gone in open.Where(l => !links.Contains(l)).ToList())
                {
                    gone.Close();
                    open.Remove(gone);
                }
                if (links.Count == 0)
                {
                    await Task.Delay(250).ConfigureAwait(false);
                    continue;
                }
                foreach (var link in links)
                    await OpenAsync(link, open).ConfigureAwait(false);

                var now = DateTime.UtcNow;
                if (now >= nextClock)
                {
                    var local = BoardLocalNow();
                    var clock = PixToneProtocol.ClockPacket(local.Hour, local.Minute, local.Second);
                    var fill = PixToneProtocol.FillPacket(PreviewFill);
                    foreach (var link in links) SendSafe(link, clock, fill);
                    nextClock = now.AddSeconds(2);
                }
                // Play state for the panels: once a second, and at once when it changes. The boards
                // answer panel keys to the sender's port, so each sender is listened on.
                var play = ReadPlayState();
                if (now >= nextPlay || _panelKick || play.State != lastPlay.State || play.Flags != lastPlay.Flags ||
                    (play.Position - lastPlay.Position).Duration() > TimeSpan.FromSeconds(3))
                {
                    _panelKick = false;
                    var playPacket = PixToneProtocol.PlayPacket(play.State, play.Flags,
                        (uint)Math.Max(0, play.Position.TotalMilliseconds),
                        (uint)Math.Max(0, play.Duration.TotalMilliseconds));
                    lastPlay = play;
                    nextPlay = now.AddSeconds(1);
                    var extra = new List<byte[]>();
                    byte[]? follow = null, own = null, alert = null;
                    try
                    {
                        alert = PanelAlert?.Invoke();
                        if (links.Any(l => l.Panel.FollowsWall)) follow = PanelSettings?.Invoke(true);
                        if (links.Any(l => !l.Panel.FollowsWall)) own = PanelSettings?.Invoke(false);
                        if (PanelPackets?.Invoke() is { } more) extra.AddRange(more);
                    }
                    catch (Exception ex)
                    {
                        _log.LogWarning("panel data: {Message}", ex.Message);
                    }
                    foreach (var link in links)
                    {
                        var settings = link.Panel.FollowsWall ? follow : own;
                        SendSafe(link, playPacket);
                        if (settings != null) SendSafe(link, settings);
                        // Lists and the web address: small, and the speaker's menu shows the lists too.
                        if (link.Screen >= 1) SendSafe(link, extra.ToArray());
                        if (alert != null && link.FullScreen) SendSafe(link, alert);
                    }
                }

                // Pictures only to panels that answer: an unreachable one must not hold up the others (a
                // failed send there used to drop every panel's sockets and pause the feed). Each panel's
                // trouble stays its own. While music or radio play the picture stays home, except for a panel
                // that shows the live wall right now.
                var suppressed = WallPreview && Suppressed();
                if (WallPreview)
                    foreach (var link in links.Where(l => l.Online && l.FullScreen && (!suppressed || l.ShowsWall)))
                    {
                        try
                        {
                            if (link.Jpeg) await SendJpegAsync(link).ConfigureAwait(false);
                            else await SendPictureAsync(link, chunk).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            _log.LogDebug("{Host} picture: {Message}", link.Host, ex.Message);
                        }
                    }
                // Wake as soon as the next frame is ready; otherwise the play state is due within a second.
                await _frameReady.WaitAsync(200).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogWarning("idle feed: {Message}", ex.Message);
                foreach (var link in open) link.Close();
                open.Clear();
                await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }

    private bool Suppressed()
    {
        try { return SuppressPreview?.Invoke() == true; }
        catch { return false; }
    }

    /// <summary>
    ///     The panel's control sender, and its picture sender: newer boards take the preview on a port of
    ///     their own ("pic" in /status), so a burst of picture chunks cannot crowd PCM out of the board's
    ///     receive buffer.
    /// </summary>
    private Task OpenAsync(PanelLink link, List<PanelLink> open)
    {
        if (link.Sender == null)
        {
            link.Sender = new PixToneSender(link.Host);
            link.NextStatus = DateTime.MinValue;
            if (!open.Contains(link)) open.Add(link);
            // Bind the local port with a first datagram, then listen for keys and the spectrum.
            var local = BoardLocalNow();
            link.Sender.SendControl(PixToneProtocol.ClockPacket(local.Hour, local.Minute, local.Second));
            var sender = link.Sender;
            _ = Task.Run(() => ListenPanel(sender, link));
            _panelKick = true;
        }
        // The picture port comes from the status poll (WatchPanels), never from a request in here: that
        // waited up to 800 ms for a panel that is off and held up every panel's picture.
        var port = link.WantPicPort;
        if (port == link.PicPort && link.PicSender != null) return Task.CompletedTask;
        link.PicSender?.Dispose();
        link.PicSender = new PixToneSender(link.Host, port);
        if (port != link.PicPort) _log.LogInformation("{Host}: preview on UDP {Port}", link.Host, port);
        link.PicPort = port;
        return Task.CompletedTask;
    }

    private void SendSafe(PanelLink link, params byte[][] datagrams)
    {
        try
        {
            foreach (var d in datagrams) link.Sender?.SendControl(d);
        }
        catch (Exception ex)
        {
            _log.LogDebug("{Host}: {Message}", link.Host, ex.Message);
        }
    }

    /// <summary>Sends the newest wall picture at this panel's width, if it has not had it yet.</summary>
    private async Task<bool> SendPictureAsync(PanelLink link, byte[] chunk)
    {
        if (link.PicSender is not { } picSender) return false;
        byte[] picture;
        int serial, originY, rows, width, frameH;
        lock (_snapGate)
        {
            if (!_snaps.TryGetValue(link.Width, out var snap) ||
                snap.Serial == 0 || snap.Serial == link.SentSerial)
                return false;
            picture = (byte[])snap.Data.Clone();
            serial = snap.Serial;
            originY = snap.Y;
            rows = snap.Rows;
            width = snap.W;
            frameH = snap.H;
            link.SentSerial = serial;
        }
        if (width < 2) width = PixToneProtocol.PreviewWidth;
        if (rows < 1) rows = 1;
        var rowBytes = width * 2;
        var packed = rows * rowBytes;
        var chunkSize = width <= 160 ? PixToneProtocol.PictureChunkBytes : PixToneProtocol.PictureChunkBytesFast;
        var frame = (byte)serial;
        var chunks = (packed + chunkSize - 1) / chunkSize;
        if (chunks > 160) chunks = 160;
        var count = (byte)chunks;
        var gap = Math.Max(1, 1000 / Math.Clamp(PreviewFps, 1, 30) / Math.Max(1, (int)count));
        for (byte i = 0; i < count; i++)
        {
            var off = i * chunkSize;
            var n = Math.Min(chunkSize, packed - off);
            picture.AsSpan(originY * rowBytes + off, n).CopyTo(chunk);
            picSender.SendControl(PixToneProtocol.PictureChunk(
                frame, i, count, (byte)originY, (byte)rows, (ushort)width, (ushort)frameH,
                (ushort)chunkSize, chunk.AsSpan(0, n)));
            if (chunkSize <= PixToneProtocol.PictureChunkBytes)
            {
                if (gap > 0) await Task.Delay(gap).ConfigureAwait(false);
            }
            else if ((i & 3) == 3)
                await Task.Delay(1).ConfigureAwait(false);
        }
        return true;
    }

    private PanelPlayInfo ReadPlayState()
    {
        try
        {
            return PlayStateSource?.Invoke() ?? default;
        }
        catch
        {
            return default;
        }
    }

    private async Task ListenPanel(PixToneSender sender, PanelLink link)
    {
        var host = link.Host;
        byte? lastSeq = null;
        var lastAt = DateTime.MinValue;
        while (true)
        {
            byte[] d;
            try
            {
                d = await sender.ReceiveAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (System.Net.Sockets.SocketException)
            {
                // Windows reports an ICMP "port unreachable" here. Keep listening.
                await Task.Delay(100).ConfigureAwait(false);
                continue;
            }
            catch
            {
                return;
            }
            link.LastHeard = DateTime.UtcNow;
            if (PixToneProtocol.TryParseSpectrum(d, out var levels))
            {
                // Several audio panels hear the same sound; the main board's spectrum is the one shown.
                if (host != Host) continue;
                _bands = levels;
                _bandsAt = DateTime.UtcNow;
                continue;
            }
            if (!PixToneProtocol.TryParseKey(d, out var key, out var seq, out var arg, out var gen)) continue;
            var now = DateTime.UtcNow;
            if (seq == lastSeq && now - lastAt < TimeSpan.FromSeconds(3)) continue;
            lastSeq = seq;
            lastAt = now;
            _log.LogInformation("panel {Host} {Key}{Value}", host, key, (key == PanelKey.Seek ? $" {arg / 10.0:0.#}%" : ""));
            try
            {
                PanelKeyPressed?.Invoke(key, arg, gen);
            }
            catch (Exception ex)
            {
                _log.LogWarning("panel key: {Message}", ex.Message);
            }
        }
    }

    private int _coverGen;
    private static readonly HttpClient CoverHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>
    ///     Shows an 80×80 cover on the audio board. An http(s) address is downloaded as an image.
    ///     Anything else is a media file, and ffmpeg grabs one frame. Null clears the slot.
    /// </summary>
    public void ShowCover(string? source)
    {
        var gen = Interlocked.Increment(ref _coverGen);
        if (string.IsNullOrWhiteSpace(source))
        {
            _shownCover = null;
            SendCoverClear();
            return;
        }
        if (!_links.Any(l => l.Panel.Enabled)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var encoded = await LoadCoverBytes(source).ConfigureAwait(false);
                if (gen != _coverGen) return;
                var rgb = encoded == null ? null : ToCoverRgb565(encoded);
                if (gen != _coverGen) return;
                if (rgb == null)
                {
                    // No picture for the new title (a film without artwork, a lost download): clear the slot,
                    // or the previous song's cover would stay on the board while the film plays.
                    ClearCoverIfCurrent(gen);
                    return;
                }
                _shownCover = rgb;
                foreach (var link in _links.Where(l => l.Panel.Enabled && l.FullScreen)) SendCover(link.Host, rgb);
            }
            catch (Exception ex)
            {
                _log.LogWarning("cover: {Message}", ex.Message);
                ClearCoverIfCurrent(gen);
            }
        });
    }

    private void ClearCoverIfCurrent(int gen)
    {
        if (gen != _coverGen) return;
        _shownCover = null;
        SendCoverClear();
    }

    private static async Task<byte[]?> LoadCoverBytes(string source)
    {
        if (source.StartsWith("data:image", StringComparison.OrdinalIgnoreCase))
        {
            var comma = source.IndexOf(',');
            if (comma < 0) return null;
            return Convert.FromBase64String(source[(comma + 1)..]);
        }
        if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (LooksLikePicture(source))
                return await CoverHttp.GetByteArrayAsync(source).ConfigureAwait(false);
        }
        // Artwork next to the file, the embedded cover, or a telling frame (not the black first seconds).
        var thumb = await MediaCover.FindAsync(source, 320).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(thumb)) return null;
        var comma2 = thumb.IndexOf(',');
        if (comma2 < 0) return null;
        return Convert.FromBase64String(thumb[(comma2 + 1)..]);
    }

    private static bool LooksLikePicture(string url)
    {
        var path = url.Split('?', 2)[0];
        return path.Contains("ytimg.com", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
    }

    private static byte[]? ToCoverRgb565(byte[] encoded)
    {
        using var bmp = SKBitmap.Decode(encoded);
        if (bmp == null || bmp.Width < 2 || bmp.Height < 2) return null;
        var info = new SKImageInfo(PixToneProtocol.CoverSize, PixToneProtocol.CoverSize, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var scaled = new SKBitmap(info);
        using (var canvas = new SKCanvas(scaled))
        {
            canvas.Clear(SKColors.Black);
            var aspect = bmp.Width / (float)bmp.Height;
            if (aspect is > 0.8f and < 1.25f)
            {
                // Nearly square (album covers): the middle, filling the tile.
                var side = Math.Min(bmp.Width, bmp.Height);
                var cropX = (bmp.Width - side) / 2;
                var cropY = (bmp.Height - side) / 2;
                canvas.DrawBitmap(bmp, new SKRect(cropX, cropY, cropX + side, cropY + side),
                    new SKRect(0, 0, info.Width, info.Height), SKSamplingOptions.Default, null);
            }
            else
            {
                // Posters and film frames: all of it, with black bars, so the title is not cut off.
                var scale = Math.Min(info.Width / (float)bmp.Width, info.Height / (float)bmp.Height);
                var w = bmp.Width * scale;
                var h = bmp.Height * scale;
                canvas.DrawBitmap(bmp, new SKRect((info.Width - w) / 2, (info.Height - h) / 2, (info.Width + w) / 2, (info.Height + h) / 2), SKSamplingOptions.Default, null);
            }
        }
        var rgb = new byte[PixToneProtocol.CoverSize * PixToneProtocol.CoverSize * 2];
        var n = 0;
        for (var y = 0; y < info.Height; y++)
        {
            for (var x = 0; x < info.Width; x++)
            {
                var c = scaled.GetPixel(x, y);
                var p = (ushort)((c.Red >> 3 << 11) | (c.Green >> 2 << 5) | (c.Blue >> 3));
                rgb[n++] = (byte)(p >> 8);
                rgb[n++] = (byte)p;
            }
        }
        return rgb;
    }

    private void SendCoverClear()
    {
        foreach (var link in _links.Where(l => l.Panel.Enabled && l.FullScreen))
        {
            try
            {
                using var sender = new PixToneSender(link.Host);
                sender.SendControl(PixToneProtocol.CoverClear());
            }
            catch (Exception ex)
            {
                _log.LogWarning("cover clear: {Message}", ex.Message);
            }
        }
    }

    private static void SendCover(string host, byte[] rgb)
    {
        using var sender = new PixToneSender(host);
        const int chunk = PixToneProtocol.PictureChunkBytes;
        var count = (byte)((rgb.Length + chunk - 1) / chunk);
        var buf = new byte[chunk];
        for (byte i = 0; i < count; i++)
        {
            var off = i * chunk;
            var n = Math.Min(chunk, rgb.Length - off);
            rgb.AsSpan(off, n).CopyTo(buf);
            sender.SendControl(PixToneProtocol.CoverChunk(i, count, buf.AsSpan(0, n)));
            Thread.Sleep(2);
        }
    }

    internal sealed class PixToneOptions
    {
        public List<AudioPanel>? Panels { get; set; }
        public string? Host { get; set; }
        public bool Selected { get; set; }
        public int Volume { get; set; } = 70;
        public bool Muted { get; set; }
        public bool WallPreview { get; set; }
        public int PreviewFps { get; set; } = 20;
        public int PreviewWidth { get; set; }
        public bool PreviewFill { get; set; }
        public bool PanelFollowsWall { get; set; }
    }

    /// <summary>Berlin local time. The NAS image is UTC unless TZ is set, and the idle clock must follow the wall.</summary>
    private static DateTime BoardLocalNow()
    {
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone);
        }
        catch (TimeZoneNotFoundException)
        {
            return DateTime.Now;
        }
    }
}
