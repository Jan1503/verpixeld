using System.Text.Json;
using CanvasManagement;
using SkiaSharp;
using verpixeld.Interfaces;
using verpixeld.Layout;
using verpixeld.MediaPlayer;

namespace verpixeld.Services;

/// <summary>What lies over the layout for a while.</summary>
/// <param name="Kind">extension, camera or image.</param>
/// <param name="Name">The extension; null for the others.</param>
/// <param name="Title">What whoever asked for it calls it.</param>
/// <param name="Until">UTC; null until it is ended.</param>
public sealed record Show(string Kind, string? Name, string? Title, DateTime? Until);

/// <summary>
///     Puts an extension, a camera or a picture over the whole wall for a while and takes it away again by
///     itself. The layout below goes on. It lies on a canvas of its own that is never saved with a layout;
///     when the schedule or the playlist loads another layout meanwhile, it is put back on top.
/// </summary>
[LogTag("SHOW")]
public sealed class ShowService : IDisposable
{
    public const string CanvasName = "Show";
    private const int ZOrder = 335;   // above the layout and the player, below the toasts (340)
    private const int MaxPictureBytes = 20 * 1024 * 1024;
    private static readonly TimeSpan CameraPatience = TimeSpan.FromSeconds(8);

    // A picture from the home network: Home Assistant's certificate often belongs to another name.
    private static readonly HttpClient Pictures = new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
    }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxPictureBytes };

    private readonly CanvasManager _canvases;
    private readonly IDisplayLayoutManager _layout;
    private readonly ICanvasContentManager _contents;
    private readonly ILayoutLoaderService _loader;
    private readonly ILogger<ShowService> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Timer _watch;

    private Show? _current;
    private Action<Canvas>? _draw;
    private CancellationTokenSource? _camera;
    private Task _cameraTask = Task.CompletedTask;
    private int _missing;

    public ShowService(CanvasManager canvases, IDisplayLayoutManager layout, ICanvasContentManager contents,
        ILayoutLoaderService loader, ILogger<ShowService> log)
    {
        _canvases = canvases;
        _layout = layout;
        _contents = contents;
        _loader = loader;
        _log = log;
        _loader.Loaded += OnLayoutLoaded;
        _canvases.DisplayResized += OnDisplayResized;
        _watch = new Timer(_ => Watch(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>What is shown now, or null.</summary>
    public Show? Current => Volatile.Read(ref _current);

    public Task<Show> ExtensionAsync(string extension, IReadOnlyDictionary<string, JsonElement>? settings, string? title, TimeSpan? duration)
    {
        var type = _contents.FindExtension(extension);
        if (settings != null) ExtensionSettings.Check(type, settings);
        return PutAsync(new Show("extension", type.DisplayName, title, End(duration)),
            _ => _contents.AssignExtension(CanvasName, type.DisplayName, settings));
    }

    /// <param name="urls">Ways to the same camera. The first one that gives a picture is used.</param>
    public Task<Show> CameraAsync(IReadOnlyList<string> urls, string? title, TimeSpan? duration)
    {
        var checkedUrls = urls.Select(u => Address(u, "rtsp", "rtsps", "http", "https")).ToList();
        if (checkedUrls.Count == 0) throw new ArgumentException("No camera address.");
        return PutAsync(new Show("camera", null, title, End(duration)), canvas =>
        {
            var cancel = _camera = new CancellationTokenSource();
            _cameraTask = Task.Run(() => RunCameraAsync(checkedUrls, canvas, cancel.Token));
        });
    }

    public async Task<Show> ImageAsync(string url, string? title, TimeSpan? duration)
    {
        var bytes = await Pictures.GetByteArrayAsync(Address(url, "http", "https"));
        var picture = SKBitmap.Decode(bytes) ?? throw new ArgumentException("This is not a picture.");
        return await PutAsync(new Show("image", null, title, End(duration)), canvas =>
        {
            using var frame = Contain(picture, canvas.Width, canvas.Height);
            canvas.SubmitCompletedFrame(frame);
        });
    }

    /// <summary>Back to the layout. False when nothing was shown.</summary>
    public async Task<bool> EndAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_current == null) return false;
            Take();
            return true;
        }
        finally { _gate.Release(); }
    }

    private async Task<Show> PutAsync(Show show, Action<Canvas> draw)
    {
        await _gate.WaitAsync();
        try
        {
            Take();
            Put(show, draw);
            _log.LogInformation("{Kind} {Name} {Until}", show.Kind, show.Title ?? show.Name,
                show.Until is { } end ? $"until {end.ToLocalTime():HH:mm:ss}" : "until it is ended");
            return show;
        }
        finally { _gate.Release(); }
    }

    private void Put(Show show, Action<Canvas> draw)
    {
        // Studio used to put new canvases above everything, so layouts may reach higher than they should.
        var top = _canvases.GetCanvasesByZOrder().Where(c => !SystemOverlayCanvases.IsSystem(c.Name)).Select(c => c.ZOrder).DefaultIfEmpty(0).Max();
        var canvas = _layout.CreateCustomCanvas(CanvasName, 0, 0, _canvases.Width, _canvases.Height, Math.Max(ZOrder, top + 1));
        try
        {
            draw(canvas);
        }
        catch
        {
            RemoveCanvas();   // an empty canvas would cover the layout with black
            throw;
        }
        _draw = draw;
        _missing = 0;
        Volatile.Write(ref _current, show);
        _watch.Change(1000, 1000);
    }

    private void Take()
    {
        _watch.Change(Timeout.Infinite, Timeout.Infinite);
        Volatile.Write(ref _current, null);
        _draw = null;
        RemoveCanvas();
    }

    private void RemoveCanvas()
    {
        _camera?.Cancel();
        _camera = null;
        try { _cameraTask.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { /* it ended with the cancellation */ }
        _contents.StopContent(CanvasName);
        var canvas = _layout.GetCanvas(CanvasName);
        _layout.RemoveCustomCanvas(CanvasName);
        if (canvas == null) return;
        canvas.Hide();
        _canvases.RemoveCanvas(canvas);
    }

    /// <summary>The same again on a new canvas: the old one is gone or has the wrong size.</summary>
    private async Task PutAgainAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_current is not { } show || _draw is not { } draw) return;
            RemoveCanvas();
            Put(show, draw);
        }
        catch (Exception ex)
        {
            _log.LogWarning("could not be put back: {Message}", ex.Message);
            Volatile.Write(ref _current, null);
        }
        finally { _gate.Release(); }
    }

    private void OnLayoutLoaded(string source)
    {
        if (_current == null) return;
        // Somebody who picks a layout wants to see it. The schedule and the playlist only change what lies below.
        _ = source is "SCHEDULER" or "PLAYLIST" or "STARTUP" ? PutAgainAsync() : EndAsync();
    }

    private void OnDisplayResized(object? sender, DisplayResizedEventArgs e)
    {
        if (_current != null) _ = Task.Run(PutAgainAsync);
    }

    private void Watch()
    {
        if (_current is not { } show) return;
        // Removed in Studio, or with a whole new set of canvases. A layout that is loading may take a moment.
        _missing = _layout.GetCanvas(CanvasName) == null ? _missing + 1 : 0;
        if (show.Until <= DateTime.UtcNow || _missing > 4) _ = EndAsync();
    }

    private async Task RunCameraAsync(List<string> urls, Canvas canvas, CancellationToken cancel)
    {
        // The first round finds out which address works, later ones reconnect to it.
        while (!cancel.IsCancellationRequested)
        {
            string? works = null;
            foreach (var url in urls)
            {
                using var streamer = new FfmpegFrameStreamer(canvas.Width, canvas.Height);
                var connected = new TaskCompletionSource();
                var ended = new TaskCompletionSource();
                streamer.OnConnected = () => connected.TrySetResult();
                streamer.OnEnded = () => ended.TrySetResult();
                streamer.Start(CameraArguments(url, canvas.Width, canvas.Height), canvas, displayFps: 25, logPrefix: "[SHOW]");
                try
                {
                    await Task.WhenAny(connected.Task, ended.Task, Task.Delay(CameraPatience, cancel));
                    if (connected.Task.IsCompleted)
                    {
                        works = url;
                        await ended.Task.WaitAsync(cancel);
                    }
                }
                catch (OperationCanceledException) { }
                streamer.Stop("[SHOW]");
                if (works != null || cancel.IsCancellationRequested) break;
            }

            if (cancel.IsCancellationRequested) return;
            if (works == null)
            {
                _log.LogWarning("the camera gives no picture");
                _ = Task.Run(EndAsync, CancellationToken.None);
                return;
            }
            urls = [works];
            try { await Task.Delay(1000, cancel); }
            catch (OperationCanceledException) { return; }
        }
    }

    internal static string CameraArguments(string url, int width, int height)
    {
        var input = url.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase)
            ? "-rtsp_transport tcp -fflags nobuffer -flags low_delay -analyzeduration 500000 -probesize 500000 "
            : "-fflags nobuffer -analyzeduration 500000 -probesize 500000 ";
        return $"-hide_banner -loglevel warning {input}-i \"{url}\" -an -f rawvideo -pix_fmt {FfmpegRawVideo.PixFmt} " +
               $"-vf \"scale={width}:{height}:force_original_aspect_ratio=decrease:flags=area," +
               $"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2\" pipe:1";
    }

    /// <summary>The address as it may stand in a command line.</summary>
    internal static string Address(string text, params string[] schemes)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) || !schemes.Contains(uri.Scheme))
            throw new ArgumentException($"An address with {string.Join(", ", schemes)} is needed.");
        return uri.AbsoluteUri.Replace("\"", "%22");
    }

    private static SKBitmap Contain(SKBitmap picture, int width, int height)
    {
        var frame = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var scale = Math.Min((float)width / picture.Width, (float)height / picture.Height);
        var (w, h) = (picture.Width * scale, picture.Height * scale);
        using var canvas = new SKCanvas(frame);
        using var image = SKImage.FromBitmap(picture);
        canvas.Clear(SKColors.Black);
        canvas.DrawImage(image, SKRect.Create((width - w) / 2, (height - h) / 2, w, h),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        canvas.Flush();
        return frame;
    }

    private static DateTime? End(TimeSpan? duration) => duration is { } d ? DateTime.UtcNow + d : null;

    public void Dispose()
    {
        _loader.Loaded -= OnLayoutLoaded;
        _canvases.DisplayResized -= OnDisplayResized;
        _watch.Dispose();
        _camera?.Cancel();
        try { _cameraTask.Wait(TimeSpan.FromSeconds(3)); }
        catch (AggregateException) { /* it ended with the cancellation */ }
    }
}
