using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace verpixeld.Common;

/// <summary>The web host the orchestrator and a wall are both built on.</summary>
public static class HostSetup
{
    public static string EnvironmentName => Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";

    /// <summary>
    ///     Empty host without FileSystemWatcher. Default <see cref="WebApplication.CreateBuilder()" /> deadlocks
    ///     on TrueNAS/K8s when volumes sit under the content root. The caller adds its settings.
    /// </summary>
    public static WebApplicationBuilder CreateBuilder(string name)
    {
        Environment.SetEnvironmentVariable("DOTNET_EnableDiagnostics", "0");
        Environment.SetEnvironmentVariable("COMPlus_EnableDiagnostics", "0");
        Environment.SetEnvironmentVariable("DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE", "false");
        Environment.SetEnvironmentVariable("DOTNET_hostBuilder__reloadConfigOnChange", "false");
        Environment.SetEnvironmentVariable("ASPNETCORE_hostBuilder__reloadConfigOnChange", "false");
        Environment.SetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER", "true");

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ApplicationName = name,
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = EnvironmentName
        });
        builder.WebHost.UseKestrel(o => o.Limits.MaxRequestBodySize = 500 * 1024 * 1024);   // video uploads
        builder.Services.AddRouting();
        return builder;
    }

    /// <summary>
    ///     One provider for everything: <see cref="HostLoggerProvider" /> writes the console line and feeds the
    ///     web page's log. verpixeld's own messages from Information (Debug when verbose), the framework's
    ///     from Warning (Information when verbose).
    /// </summary>
    public static void AddVerpixeldLogging(this WebApplicationBuilder builder, LogService logService, bool verbose)
    {
        builder.Services.AddSingleton(logService);
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new HostLoggerProvider(logService));
        builder.Logging.SetMinimumLevel(verbose ? LogLevel.Debug : LogLevel.Information);
        builder.Logging.AddFilter("Microsoft", verbose ? LogLevel.Information : LogLevel.Warning);
        // Routing/endpoint/result messages come several per request: too many even for verbose.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("System", verbose ? LogLevel.Information : LogLevel.Warning);
        if (verbose) Console.WriteLine("[CONFIG] Verbose logging enabled");
    }

    /// <summary>An exception becomes a JSON answer; slow requests are logged when verbose.</summary>
    public static void UseErrorAnswers(this WebApplication app, bool verbose) => app.Use(async (context, next) =>
    {
        var sw = Stopwatch.StartNew();
        try
        {
            await next();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // the browser closed the connection
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] Unhandled exception: {ex.Message}");
            Console.WriteLine($"[ERROR] Stack: {ex.StackTrace}");
            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }
            context.Response.StatusCode = 500;
            await context.Response.WriteAsJsonAsync(new { success = false, error = ex.Message });
        }

        if (verbose && sw.ElapsedMilliseconds > 500)
            Console.WriteLine($"[SLOW] {context.Request.Method} {context.Request.Path} took {sw.ElapsedMilliseconds}ms");
    });

    /// <summary>CORS headers, and a log line per request when verbose.</summary>
    public static void UseCorsAndRequestLog(this WebApplication app, bool verbose)
    {
        // Not for the web log's own polling (every poll would add a line and the log would fill with itself)
        // nor for static files.
        if (verbose)
            app.Use(async (context, next) =>
            {
                var path = context.Request.Path;
                if (path.Value?.Contains("/logs", StringComparison.Ordinal) != true && !Path.HasExtension(path.Value))
                    Console.WriteLine($"[REQUEST] {context.Request.Method} {path}{context.Request.QueryString}");
                await next();
            });

        app.Use(async (context, next) =>
        {
            context.Response.Headers["Access-Control-Allow-Origin"] = "*";
            context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, DELETE";
            context.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
            if (context.Request.Method == "OPTIONS")
            {
                context.Response.StatusCode = 200;
                return;
            }

            await next();
        });
    }
}
