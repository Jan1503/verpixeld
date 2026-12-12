using verpixeld.Hardware;
using verpixeld.Interfaces;
using CanvasManagement.Interfaces;
using CanvasManagement;
using System.Diagnostics;
using verpixeld.Configuration;
using verpixeld.Services;

namespace verpixeld.WebApi;

/// <summary>
///     Status and restart of this wall
/// </summary>
[LogTag("REBOOT")]
public static class SystemEndpoints
{
    /// <summary>Set when the endpoints are mapped; handlers in helper methods log through it too.</summary>
    private static ILogger Log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public static void MapSystemEndpoints(this WebApplication app)
    {
        Log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SystemEndpoints));
        var canvasManager = app.Services.GetRequiredService<CanvasManager>();
        var renderService = app.Services.GetRequiredService<IRenderService>();
        var outputRuntime = app.Services.GetRequiredService<OutputRuntime>();
        var render = app.Services.GetRequiredService<IRenderService>();
        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();

        // System status
        app.MapGet("/api/status", () =>
        {
            var uptime = DateTime.UtcNow - Process.GetCurrentProcess().StartTime.ToUniversalTime();
            var fps = renderService.CurrentFps;

            var resolution = $"{outputRuntime.Width}x{outputRuntime.Height}";

            var isRunning = canvasManager.GetCanvases.Count > 0;

            var status = new SystemStatus(
                LocalAddress.Get()?.ToString() ?? "Unknown",
                isRunning,
                canvasManager.GetFilterCount(),
                resolution,
                (long)uptime.TotalSeconds,
                $"{uptime.Days}d {uptime.Hours}h {uptime.Minutes}m",
                fps > 0 ? $"{fps:F1}" : "--",
                AppPaths.RunningInContainer()
            );
            return ApiResponse.Ok(status);
        });

        // Ends this wall; the orchestrator starts it again.
        app.MapPost("/api/system/reboot", () =>
        {
            Log.LogInformation("Restart requested — stopping the process");
            _ = Task.Run(async () =>
            {
                await Task.Delay(800);
                lifetime.StopApplication();
            });
            return ApiResponse.Ok(new { mode = "wall", message = "This wall is restarting." });
        });

        app.MapPost("/api/system/restart-render", () =>
        {
            try
            {
                Log.LogInformation("[API] Render loop restart requested");
                render.Restart();
                return ApiResponse.Ok("Render loop restarted successfully.");
            }
            catch (Exception ex)
            {
                Log.LogError("[API] Render loop restart failed: {Message}", ex.Message);
                return ApiResponse.Fail($"Failed to restart render loop: {ex.Message}");
            }
        });
    }
}
