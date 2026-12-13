using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using verpixeld.Configuration;
using verpixeld.Interfaces;
using verpixeld.Layout;
using verpixeld.MediaPlayer.Audio;
using verpixeld.Services;
using verpixeld.Walls;
using verpixeld.WebApi;

namespace verpixeld;

/// <summary>
///     One wall: rendering, media, layouts, output. Started by the orchestrator (verpixeld.Orchestrator), which
///     writes a <see cref="WallStart" /> to standard input and keeps it open for as long as the wall should run.
/// </summary>
public static class Program
{
    public static async Task<int> Main()
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);   // read by the orchestrator
        try
        {
            var line = await Console.In.ReadLineAsync();
            if (string.IsNullOrWhiteSpace(line))
            {
                Console.Error.WriteLine("This program is started by verpixeld, one process per wall. Start verpixeld instead.");
                return 2;
            }
            WallScope.Use(JsonSerializer.Deserialize<WallStart>(line)!);
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            Console.Error.WriteLine($"[INIT] The start message is not usable: {e.Message}");
            return 2;
        }

        await RunAsync();   // a method of its own: paths must not be looked up before the wall is known
        return 0;
    }

    private static async Task RunAsync()
    {
        AppPaths.EnsureDirectories();

        var builder = HostSetup.CreateBuilder("verpixeld.Wall");
        builder.Configuration
            .AddJsonFile(AppPaths.AppSettings, optional: false, reloadOnChange: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["WebServer:HttpPort"] = WallScope.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)
            });
        builder.WebHost.ConfigureKestrel(o =>
            o.Listen(System.Net.IPAddress.Loopback, WallScope.Port, l => l.Protocols = HttpProtocols.Http1));

        var logService = new LogService();
        logService.Install();
        builder.Host.ConfigureHostOptions(opts => opts.ShutdownTimeout = TimeSpan.FromSeconds(2));

        var appConfig = builder.Configuration.GetSection(AppOptions.SectionName).Get<AppOptions>() ?? new AppOptions();
        builder.AddVerpixeldLogging(logService, appConfig.VerboseLogging);
        logService.ConsoleAll = appConfig.VerboseLogging || string.Equals(appConfig.ConsoleLog, "all", StringComparison.OrdinalIgnoreCase);
        if (!logService.ConsoleAll)
            Console.WriteLine("[LOG] Console: warnings, errors and health only after the first minute (App:ConsoleLog=all for everything; the web UI log has it all)");

        builder.Services.AddAppConfiguration(builder.Configuration);
        builder.Services.AddVerpixeldHost(builder.Configuration);
        Console.WriteLine($"[INIT] wall '{WallScope.Name}' ({WallScope.Id}), settings {AppSettingsStore.ConfigPath}");

        var app = builder.Build();
        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Register(() => StopRuntime(app.Services));

        app.UseErrorAnswers(appConfig.VerboseLogging);
        app.UseCorsAndRequestLog(appConfig.VerboseLogging);
        app.MapVerpixeldEndpoints();
        app.MapInternalEndpoints();
        app.MapHealth();

        // The audio board panel works without a page open; start its bridge now.
        app.Services.GetRequiredService<PanelBridgeService>();
        app.Services.GetRequiredService<HaAudioDevice>();

        StopWithOrchestrator(lifetime);

        // Bind HTTP before hardware / DNS-ish work, so a hang there does not look like a dead wall.
        await app.StartAsync();
        Console.WriteLine("[WEB] Listening — intro and default layout continue in the background");

        try
        {
            HostRuntime.Start(app.Services);
            HostRuntime.LogDiscovery(app.Services);
            await app.Services.GetRequiredService<StartupService>().ShowIntroAsync();
            await app.Services.GetRequiredService<WallStartup>().StartLocalModeAsync();
            await app.WaitForShutdownAsync();
        }
        finally
        {
            await app.StopAsync();
            Console.WriteLine("Application shutdown complete.");
        }
    }

    private static void MapHealth(this WebApplication app) => app.MapHealthChecks("/health", new HealthCheckOptions
    {
        ResponseWriter = async (context, report) =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new
            {
                status = report.Status.ToString(),
                totalDuration = report.TotalDuration.TotalMilliseconds,
                checks = report.Entries.Select(e => new
                {
                    name = e.Key,
                    status = e.Value.Status.ToString(),
                    description = e.Value.Description,
                    duration = e.Value.Duration.TotalMilliseconds,
                    data = e.Value.Data
                })
            });
        }
    });

    /// <summary>The orchestrator holds our standard input open; it closes when we should stop or the orchestrator is gone.</summary>
    private static void StopWithOrchestrator(IHostApplicationLifetime lifetime)
    {
        var watch = new Thread(() =>
        {
            while (Console.In.ReadLine() != null) { }
            lifetime.StopApplication();
        }) { IsBackground = true, Name = "orchestrator-watch" };
        watch.Start();
    }

    private static void StopRuntime(IServiceProvider sp)
    {
        TryStop(() => sp.GetRequiredService<PulseAudioEventService>().StopAsync(CancellationToken.None).GetAwaiter().GetResult());
        TryStop(() => sp.GetRequiredService<HealthMonitoringService>().Stop());
        TryStop(() => sp.GetRequiredService<VoiceCommandService>().Stop());
        TryStop(() => sp.GetRequiredService<HomeAssistantService>().Stop());
        TryStop(() => sp.GetRequiredService<HaWallDevice>().Dispose());
        TryStop(() => sp.GetRequiredService<HaAudioDevice>().Dispose());
        TryStop(() => sp.GetRequiredService<HaToastService>().Dispose());
        TryStop(() => sp.GetRequiredService<ShowService>().Dispose());
        TryStop(() => sp.GetRequiredService<ILayoutScheduleManager>().Stop());
        TryStop(() => sp.GetRequiredService<NightModeManager>().Dispose());
        TryStop(() => sp.GetRequiredService<AlertService>().Dispose());
        TryStop(() => sp.GetRequiredService<LocalCameraService>().Dispose());

        var render = sp.GetRequiredService<IRenderService>();
        TryStop(render.Stop);
        if (render is IDisposable d)
            TryStop(d.Dispose);

        Console.WriteLine("[SHUTDOWN] All services stopped");
    }

    private static void TryStop(Action action)
    {
        try { action(); }
        catch (Exception ex) { Console.WriteLine($"[SHUTDOWN] {ex.Message}"); }
    }
}
