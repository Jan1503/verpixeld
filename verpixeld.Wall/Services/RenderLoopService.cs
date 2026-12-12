using CanvasManagement;
using SkiaSharp;
using verpixeld.Hardware;

namespace verpixeld.Services;

/// <summary>
///     Service that manages the render loop between CanvasManager and the matrix hardware
/// </summary>
[LogTag("RENDER")]
public class RenderLoopService : IRenderService, IDisposable
{
    private readonly ILogger<RenderLoopService> _log;

    private readonly CanvasManager _canvasManager;
    private readonly IMatrixRenderer _matrixRenderer;
    private readonly ImageCorrectionService? _imageCorrection;

    private bool _disposed;

    // FPS tracking
    private int _frameCount;
    private DateTime _lastFpsReport = DateTime.UtcNow;

    /// <summary>
    ///     Creates a new render loop service
    /// </summary>
    public RenderLoopService(CanvasManager canvasManager, IMatrixRenderer matrixRenderer, ILogger<RenderLoopService> log, ImageCorrectionService? imageCorrection = null, MediaPlayer.Audio.PixToneOutputService? board = null)
    {
        _log = log;
        _canvasManager = canvasManager;
        _matrixRenderer = matrixRenderer;
        _imageCorrection = imageCorrection;
        _board = board;

        // Subscribe to canvas manager render events
        _canvasManager.RenderCompleted += OnRenderCompleted;
        // The audio panel's wall picture is taken before the wall brightness: the panel has its own.
        if (_board != null) _canvasManager.CompositeReady += OnCompositeReady;
    }

    private void OnCompositeReady(object? sender, SKBitmap bitmap)
    {
        try
        {
            _board?.NoteFrame(bitmap);
        }
        catch (Exception ex)
        {
            _log.LogDebug("Panel preview: {Message}", ex.Message);
        }
    }

    private readonly MediaPlayer.Audio.PixToneOutputService? _board;

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    public double CurrentFps { get; private set; }

    public long TotalFrames { get; private set; }

    public bool IsRunning => _canvasManager.GetCanvases.Count > 0;

    public event EventHandler<RenderEventArgs>? FrameRendered;

    /// <summary>
    ///     Start the render loop
    /// </summary>
    public void Start()
    {
        _log.LogInformation("Starting render loop...");
        _matrixRenderer.Initialize();
        _canvasManager.Run();

        // Give the rendering loop time to start
        Thread.Sleep(100);
        _log.LogInformation("Render loop started");
    }

    /// <summary>
    ///     Stop the render loop
    /// </summary>
    public void Stop()
    {
        _log.LogInformation("Stopping render loop...");
        _canvasManager.Stop();
        _log.LogInformation("Render loop stopped");
    }

    /// <summary>
    ///     Restart the render loop
    /// </summary>
    public void Restart()
    {
        _log.LogInformation("Restarting render loop...");
        Stop();
        Thread.Sleep(100);
        Start();
        _log.LogInformation("Render loop restarted");
    }

    /// <summary>
    ///     Handles render completed events from CanvasManager
    /// </summary>
    /// <remarks>
    ///     ⚠️ WARNING: The bitmap is a direct reference to internal state.
    ///     - DO NOT store the bitmap reference
    ///     - DO use it immediately and synchronously
    ///     The one sanctioned in-place edit is the global image correction below: the compositor fully
    ///     rewrites this bitmap every frame, so an in-place LUT never compounds and it lets a SINGLE
    ///     correction govern every output mode AND the web preview (which reads this same reference).
    /// </remarks>
    private void OnRenderCompleted(object? sender, SKBitmap bitmap)
    {
        try
        {
            var startTime = DateTime.UtcNow;

            // Global image correction for ALL output modes + the web preview (no-op when identity).
            // Skipped for renderers that bake the correction into their own higher-depth LUT (network path),
            // so the 8-bit composite is not requantised before its 8->13-bit expansion.
            if (!_matrixRenderer.HandlesColorCorrection)
                _imageCorrection?.Apply(bitmap);

            MaybeSyncNetworkColorDepth();

            // Render to matrix hardware. The audio panel's preview was sampled before the brightness.
            _matrixRenderer.RenderFrame(bitmap);

            var renderTime = DateTime.UtcNow - startTime;

            // Track FPS
            _frameCount++;
            TotalFrames++;
            var now = DateTime.UtcNow;

            // Report FPS every 60 seconds
            var elapsed = (now - _lastFpsReport).TotalSeconds;
            if (elapsed >= 60)
            {
                CurrentFps = _frameCount / elapsed;
                var memory = GC.GetTotalMemory(false) / 1024 / 1024;

                _log.LogInformation("FPS: {CurrentFps:F1} | Memory: {Memory}MB | Total Frames: {TotalFrames}", CurrentFps, memory, TotalFrames);
                _frameCount = 0;
                _lastFpsReport = now;
            }

            // Fire event for any additional processing
            FrameRendered?.Invoke(this, new RenderEventArgs
            {
                Frame = bitmap,
                RenderTime = renderTime,
                FrameNumber = TotalFrames
            });
        }
        catch (Exception ex)
        {
            _log.LogError("[RENDER ERROR] {Message}", ex.Message);
        }
    }

    // Network wall only: 8-bit/triple when every visible canvas asked for 8, otherwise 14-bit/double.
    // Hidden / fully-transparent canvases do not vote. HDMI / SPI / GPIO / simulation have no streamer.
    private void MaybeSyncNetworkColorDepth()
    {
        var net = (_matrixRenderer as OutputRuntime)?.As<NetworkMatrixRenderer>()
                  ?? _matrixRenderer as NetworkMatrixRenderer;
        if (net == null) return;
        var want = net.SeamCalibrateBits is 8 or 14
            ? net.SeamCalibrateBits
            : DesiredPanelColorBits(_canvasManager);
        net.SyncLiveColorBits(want);
    }

    private static int DesiredPanelColorBits(CanvasManager cm)
    {
        var any = false;
        foreach (var (_, canvas) in cm.GetCanvases)
        {
            if (canvas.IsHidden || canvas.Opacity < 0.01f) continue;
            any = true;
            if (canvas.PanelColorBits >= 14) return 14;
        }

        return any ? 8 : 14;
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
            return;

        if (disposing)
        {
            _canvasManager.RenderCompleted -= OnRenderCompleted;
            _canvasManager.CompositeReady -= OnCompositeReady;
            _matrixRenderer.Shutdown();
        }

        _disposed = true;
    }
}
