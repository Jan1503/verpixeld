using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace verpixeld.Orchestrator;

/// <summary>Puts the program together. Nothing here knows how a wall renders or what it plays.</summary>
public static class OrchestratorApp
{
    /// <param name="paths">The installation.</param>
    /// <param name="appDir">Folder with the shipped settings, Extensions, Filters and Fonts.</param>
    /// <param name="wallProgram">verpixeld.Wall.dll</param>
    /// <param name="address">Where to listen; everywhere by default.</param>
    public static WebApplication Create(InstallPaths paths, string appDir, string wallProgram, LogService logService,
        bool verbose = false, IPAddress? address = null)
    {
        SharedFolders.Prepare(paths, appDir);
        WallMigration.Run(paths, appDir, HostSetup.EnvironmentName, Environment.GetEnvironmentVariables(),
            line => Console.WriteLine($"[WALLS] {line}"));

        var walls = new WallStore(paths);
        var shared = SharedMigration.Run(paths, walls, line => Console.WriteLine($"[SHARED] {line}"));

        var saved = Path.Combine(paths.Config, "appsettings.json");
        var builder = HostSetup.CreateBuilder("verpixeld");
        builder.Configuration
            .AddJsonFile(Path.Combine(appDir, "appsettings.json"), optional: true, reloadOnChange: false)
            .AddJsonFile(Path.Combine(appDir, $"appsettings.{HostSetup.EnvironmentName}.json"), optional: true, reloadOnChange: false)
            .AddEnvironmentVariables()
            .AddJsonFile(saved, optional: true, reloadOnChange: false);

        builder.AddVerpixeldLogging(logService, verbose);
        logService.ConsoleAll = verbose;
        builder.Host.ConfigureHostOptions(o => o.ShutdownTimeout = TimeSpan.FromSeconds(10));   // the walls stop first

        var server = builder.Configuration.GetSection(WebServerOptions.SectionName).Get<WebServerOptions>() ?? new WebServerOptions();
        var certificates = new CertificateService(CertificateFile(server.CertificatePath, paths, appDir), server.CertificatePassword);
        var certificate = server.EnableHttps ? certificates.GetOrCreateCertificate() : null;
        if (certificate is { HasPrivateKey: false }) certificate = null;
        builder.WebHost.ConfigureKestrel(o => Listen(o, address ?? IPAddress.IPv6Any, server, certificate));

        builder.Services.AddSingleton(walls);
        builder.Services.AddSingleton(shared);
        builder.Services.AddSingleton(sp => new WallProcesses(sp.GetRequiredService<WallStore>(), shared, paths,
            wallProgram, logService, sp.GetRequiredService<ILogger<WallProcesses>>()));

        var app = builder.Build();
        var store = app.Services.GetRequiredService<WallStore>();
        var processes = app.Services.GetRequiredService<WallProcesses>();
        app.Lifetime.ApplicationStarted.Register(processes.StartAll);
        app.Lifetime.ApplicationStopping.Register(processes.Dispose);

        app.UseErrorAnswers(verbose);
        if (certificate != null) app.UseHttpsRedirect(server.HttpsPort);
        app.UseCorsAndRequestLog(verbose);
        app.UsePageFiles();
        app.UseRouting();   // after the files: the route that catches everything would hide them
        app.MapPages(store, processes);
        app.MapHealth(store, processes);
        app.MapGet("/test", () => Results.Text("HTTPS is working!"));
        app.MapSystemEndpoints();
        // In a container only the Config volume is kept; on a Pi the settings lie next to the program.
        app.MapCertificateEndpoints(certificates, new SettingsFile(
            InstallPaths.RunningInContainer() ? saved : Path.Combine(appDir, "appsettings.json")));
        app.MapSharedEndpoints(shared, processes);
        app.MapWallEndpoints(store, processes);
        return app;
    }

    private static void Listen(KestrelServerOptions options, IPAddress address, WebServerOptions server, X509Certificate2? certificate)
    {
        // HTTP/1.1 only to avoid a warning
        options.Listen(address, server.HttpPort, o => o.Protocols = HttpProtocols.Http1);
        Console.WriteLine($"[SERVER] HTTP enabled on port {server.HttpPort}");
        if (certificate == null)
        {
            Console.WriteLine(server.EnableHttps
                ? "[SERVER] HTTPS NOT enabled - certificate missing or has no private key"
                : "[SERVER] HTTPS disabled via configuration (WebServer:EnableHttps = false)");
            return;
        }
        options.Listen(address, server.HttpsPort, o =>
        {
            o.Protocols = HttpProtocols.Http1;
            o.UseHttps(https =>
            {
                https.ServerCertificate = certificate;
                https.SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13;
            });
        });
        Console.WriteLine($"[SERVER] HTTPS enabled on port {server.HttpsPort} (TLS 1.2/1.3)");
    }

    /// <summary>HTTP goes to HTTPS unless the caller asks to stay (X-Allow-HTTP).</summary>
    private static void UseHttpsRedirect(this WebApplication app, int port) => app.Use(async (context, next) =>
    {
        if (context.Request.Scheme == "http" && !context.Request.Headers.ContainsKey("X-Allow-HTTP"))
        {
            context.Response.Redirect($"https://{context.Request.Host.Host}:{port}{context.Request.Path}{context.Request.QueryString}", false);
            return;
        }
        await next();
    });

    /// <summary>An existing file wins; a new one goes to Config in a container and next to the program on a Pi.</summary>
    internal static string CertificateFile(string? wanted, InstallPaths paths, string appDir)
    {
        if (!string.IsNullOrWhiteSpace(wanted) && Path.IsPathRooted(wanted)) return wanted;
        var name = Path.GetFileName(string.IsNullOrWhiteSpace(wanted) ? "server.pfx" : wanted);
        var inConfig = Path.Combine(paths.Config, name);
        var nextTo = Path.Combine(appDir, name);
        if (File.Exists(inConfig)) return inConfig;
        return File.Exists(nextTo) || !InstallPaths.RunningInContainer() ? nextTo : inConfig;
    }
}
