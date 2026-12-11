using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using verpixeld.Configuration;
using verpixeld.Hardware;
using verpixeld.Interfaces;
using verpixeld.Layout;
using verpixeld.MediaPlayer.Audio;
using verpixeld.Services;
using verpixeld.Walls;
using verpixeld.WebApi;

namespace verpixeld;

public class Program
{
    private static bool _verboseLogging;

    public static async Task Main(string[] args)
    {
        if (WallScope.IsExtra) Console.OutputEncoding = new System.Text.UTF8Encoding(false);   // read by the main host
        ParseCommandLineArgs(args);
        AppPaths.EnsureDirectories();

        // CreateBuilder() watches the content root with inotify. TrueNAS mounts
        // /app/Data|/app/Config|/app/Media under that root, so the watcher hangs
        // before Kestrel binds (Portainer then only shows the last stdout line).
        var builder = CreateContainerHost(args);
        var logService = new LogService();
        logService.Install();
        Console.WriteLine($"[INIT] host builder ready (persist {AppSettingsStore.ConfigPath})");

        builder.Host.ConfigureHostOptions(opts => opts.ShutdownTimeout = TimeSpan.FromSeconds(2));
        builder.Services.AddAppConfiguration(builder.Configuration);
        builder.Services.AddVerpixeldHost(builder.Configuration, logService);

        var appConfig = builder.Configuration.GetSection(AppOptions.SectionName).Get<AppOptions>();
        var useVerboseLogging = _verboseLogging || (appConfig?.VerboseLogging ?? false);
        ConfigureLogging(builder, useVerboseLogging, logService);
        logService.ConsoleAll = useVerboseLogging ||
                                string.Equals(appConfig?.ConsoleLog, "all", StringComparison.OrdinalIgnoreCase);
        if (!logService.ConsoleAll)
            Console.WriteLine("[LOG] Console: warnings, errors and health only after the first minute (App__ConsoleLog=all for everything; the web UI log has it all)");

        var webServerOptions = builder.Configuration.GetSection(WebServerOptions.SectionName).Get<WebServerOptions>()
                               ?? new WebServerOptions();

        var certPath = webServerOptions.CertificatePath;
        var certPassword = webServerOptions.CertificatePassword;
        certPath = AppPaths.ResolveWritableConfigFile(certPath, "server.pfx");

        var certService = new CertificateService(certPath, certPassword);
        builder.Services.AddSingleton(certService);

        System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null;
        if (webServerOptions.EnableHttps)
            certificate = certService.GetOrCreateCertificate();

        builder.WebHost.ConfigureKestrelEndpoints(
            certificate,
            webServerOptions.HttpPort,
            webServerOptions.HttpsPort,
            webServerOptions.EnableHttps);

        var app = builder.Build();

        var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
        var stopOnce = 0;
        void OnStopping()
        {
            if (Interlocked.Exchange(ref stopOnce, 1) != 0) return;
            StopRuntime(app.Services);
        }
        lifetime.ApplicationStopping.Register(OnStopping);

        app.UseDisplayMiddleware(
            certificate,
            useVerboseLogging,
            webServerOptions.HttpsPort,
            webServerOptions.EnableHttps);
        app.UseDisplayStaticFiles();
        app.MapUtilityEndpoints();

        app.MapDisplayEndpointsWithContext();
        app.MapLayoutEndpoints();
        app.MapBrightnessEndpoints();
        app.MapNightModeEndpoints();
        app.MapScheduleEndpoints();
        app.MapMediaPlayerEndpoints();
        app.MapNetworkShareEndpoints();
        app.MapYouTubeEndpoints();
        app.MapFavoritesEndpoints();
        app.MapAudioEndpoints();
        app.MapRadioEndpoints();
        // The audio board panel works without a page open; start its bridge now.
        app.Services.GetRequiredService<verpixeld.MediaPlayer.Audio.PanelBridgeService>();
        app.Services.GetRequiredService<PanelHomeService>();
        app.Services.GetRequiredService<verpixeld.Services.HaAudioDevice>();
        app.MapVisualizerEndpoints();
        app.MapSettingsEndpoints();
        app.MapOutputSettingsEndpoints();
        app.MapImageCorrectionEndpoints();
        app.MapNetworkConfigEndpoints();
        app.MapSeamEndpoints();
        app.MapLogEndpoints();
        app.MapAlertEndpoints();
        app.MapAiEndpoints();
        app.MapVoiceEndpoints();
        app.MapMusicSearchEndpoints();
        app.MapMusicQueueEndpoints();
        app.MapWeatherEndpoints();
        app.MapCameraEndpoints();
        app.MapImageEndpoints();
        app.MapPreviewEndpoints();
        app.MapNowPlayingEndpoints();
        app.MapHomeAssistantEndpoints();
        app.MapPanelHomeEndpoints();
        app.MapGeoEndpoints();
        app.MapPlaylistEndpoints();
        app.MapCanvasRotationEndpoints();
        app.MapWallEndpoints();

        if (WallScope.IsExtra) StopWithMainHost(lifetime);

        app.MapHealthChecks("/health", new HealthCheckOptions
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

        app.MapGet("/", (HttpContext context) =>
        {
            // The page itself is always revalidated; the scripts and styles it names carry content versions.
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Content(WebUIProvider.GetIndexHtml(), "text/html; charset=utf-8");
        });

        var shutdownCts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            Console.WriteLine("\nShutdown requested...");
            OnStopping();
            shutdownCts.Cancel();
        };

        // Bind HTTP before hardware / DNS-ish work. A hang in GPIO or GetHostEntry
        // used to leave the NAS container "running" with a dead website.
        await app.StartAsync();
        Console.WriteLine("[WEB] Listening — intro and default layout continue in the background");

        try
        {
            var localIp = StartupService.GetLocalIPAddress();
            Console.WriteLine("\n╔════════════════════════════════════════════════════════╗");
            Console.WriteLine("║  ╦  ╦╔═╗╦═╗╔═╗╦═╗ ╦╔═╗╦  ╔╦╗                           ║");
            Console.WriteLine("║  ╚╗╔╝║╣ ╠╦╝╠═╝║╔╩╦╝║╣ ║   ║║  LED Matrix Control       ║");
            Console.WriteLine("║   ╚╝ ╚═╝╩╚═╩  ╩╩ ╚═╚═╝╩═╝═╩╝                           ║");
            Console.WriteLine("╠════════════════════════════════════════════════════════╣");
            Console.WriteLine($"║  HTTP:  http://{localIp}:{webServerOptions.HttpPort}");
            if (webServerOptions.EnableHttps)
                Console.WriteLine($"║  HTTPS: https://{localIp}:{webServerOptions.HttpsPort}");
            Console.WriteLine("╚════════════════════════════════════════════════════════╝\n");

            HostRuntime.Start(app.Services);
            HostRuntime.LogDiscovery(app.Services);

            await app.Services.GetRequiredService<StartupService>().ShowIntroAsync();
            await app.Services.GetRequiredService<HostOrchestrator>().StartLocalModeAsync();
            if (!WallScope.IsExtra) app.Services.GetRequiredService<WallHostService>().StartAll();
            await app.WaitForShutdownAsync(shutdownCts.Token);
        }
        finally
        {
            await app.StopAsync();
            Console.WriteLine("Application shutdown complete.");
        }
    }

    /// <summary>The main host holds our standard input open; it closes when we should stop or the host is gone.</summary>
    private static void StopWithMainHost(IHostApplicationLifetime lifetime)
    {
        var watch = new Thread(() =>
        {
            while (Console.In.ReadLine() != null) { }
            lifetime.StopApplication();
        }) { IsBackground = true, Name = "main-host-watch" };
        watch.Start();
    }

    private static void StopRuntime(IServiceProvider sp)
    {
        if (!WallScope.IsExtra) TryStop(() => sp.GetRequiredService<WallHostService>().Dispose());
        try
        {
            sp.GetRequiredService<PulseAudioEventService>().StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SHUTDOWN] PulseAudio: {ex.Message}");
        }

        TryStop(() => sp.GetRequiredService<HealthMonitoringService>().Stop());
        TryStop(() => sp.GetRequiredService<VoiceCommandService>().Stop());
        TryStop(() => sp.GetRequiredService<HomeAssistantService>().Stop());
        TryStop(() => sp.GetRequiredService<HaWallDevice>().Dispose());
        TryStop(() => sp.GetRequiredService<HaAudioDevice>().Dispose());
        TryStop(() => sp.GetRequiredService<HaToastService>().Dispose());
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

    private static void ParseCommandLineArgs(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
            switch (args[i].ToLower())
            {
                case "-v":
                case "--verbose":
                    _verboseLogging = true;
                    Console.WriteLine("[CONFIG] Verbose logging enabled");
                    break;
                case "-h":
                case "--help":
                    PrintHelp();
                    Environment.Exit(0);
                    break;
            }
    }

    private static void PrintHelp()
    {
        Console.WriteLine("verpixeld - LED Matrix Control System");
        Console.WriteLine();
        Console.WriteLine("Usage: verpixeld [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  -v, --verbose    Enable verbose web server logging");
        Console.WriteLine("  -h, --help       Show this help message");
        Console.WriteLine();
        Console.WriteLine("Ports:");
        Console.WriteLine("  HTTP:  5000");
        Console.WriteLine("  HTTPS: 5001 (for camera streaming)");
        Console.WriteLine();
        Console.WriteLine("Configuration:");
        Console.WriteLine("  Settings can be configured in appsettings.json");
        Console.WriteLine();
        Console.WriteLine("Health Check:");
        Console.WriteLine("  GET /health - Returns system and display health status");
    }

    /// <summary>
    ///     One provider for everything: <see cref="HostLoggerProvider"/> writes the console line and feeds the
    ///     web page's log. verpixeld's own messages from Information (Debug when verbose), the framework's
    ///     from Warning (Information when verbose).
    /// </summary>
    private static void ConfigureLogging(WebApplicationBuilder builder, bool verbose, LogService logService)
    {
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new HostLoggerProvider(logService));
        builder.Logging.SetMinimumLevel(verbose ? LogLevel.Debug : LogLevel.Information);
        builder.Logging.AddFilter("Microsoft", verbose ? LogLevel.Information : LogLevel.Warning);
        // Routing/endpoint/result messages come several per request: too many even for verbose.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("System", verbose ? LogLevel.Information : LogLevel.Warning);
        if (verbose)
            Console.WriteLine("[CONFIG] Verbose logging enabled");
    }

    /// <summary>
    ///     Empty host + JSON/env config without FileSystemWatcher. Default
    ///     <see cref="WebApplication.CreateBuilder()"/> deadlocks on TrueNAS/K8s
    ///     when volumes sit under the content root.
    /// </summary>
    private static WebApplicationBuilder CreateContainerHost(string[] args)
    {
        Environment.SetEnvironmentVariable("DOTNET_EnableDiagnostics", "0");
        Environment.SetEnvironmentVariable("COMPlus_EnableDiagnostics", "0");
        Environment.SetEnvironmentVariable("DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE", "false");
        Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
        Environment.SetEnvironmentVariable("ASPNETCORE_hostBuilder__reloadConfigOnChange", "false");
        Environment.SetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER", "true");

        var envName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
        var contentRoot = AppContext.BaseDirectory;
        Console.Error.WriteLine($"[INIT] building host (env={envName}, no file watchers)...");

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = "verpixeld",
            ContentRootPath = contentRoot,
            WebRootPath = Path.Combine(contentRoot, "wwwroot"),
            EnvironmentName = envName
        });

        if (WallScope.IsExtra)
            // Its own file only: the image defaults and environment describe the main wall.
            builder.Configuration
                .AddJsonFile(AppPaths.AppSettingsOverlay, optional: false, reloadOnChange: false)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["WebServer:HttpPort"] = WallScope.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["WebServer:EnableHttps"] = "false"
                });
        else builder.Configuration
            .AddJsonFile(Path.Combine(contentRoot, "appsettings.json"), optional: false, reloadOnChange: false)
            .AddJsonFile(Path.Combine(contentRoot, $"appsettings.{envName}.json"), optional: true, reloadOnChange: false)
            .AddEnvironmentVariables()
            .AddJsonFile(AppPaths.AppSettingsOverlay, optional: true, reloadOnChange: false);

        if (File.Exists(AppPaths.AppSettingsOverlay))
            Console.Error.WriteLine($"[INIT] config overlay {AppPaths.AppSettingsOverlay}");

        builder.WebHost.UseKestrel();
        builder.Services.AddRouting();
        Console.Error.WriteLine("[INIT] host created");
        return builder;
    }
}
