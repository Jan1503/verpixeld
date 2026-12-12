using verpixeld.Common;
using verpixeld.Orchestrator;

if (args.Any(a => a is "-h" or "--help"))
{
    Console.WriteLine("""
        verpixeld - LED Matrix Control System

        Usage: verpixeld [options]

          -v, --verbose    Log every request of the web server
          -h, --help       Show this help message

        The web page is at http://<this machine>:5000 and https://<this machine>:5001 unless appsettings.json
        says otherwise (WebServer). Each wall has its own settings, changed on its page.
        GET /health reports the state of all walls.
        """);
    return;
}

var folder = AppContext.BaseDirectory;
var log = new LogService();
log.Install();
var app = OrchestratorApp.Create(new InstallPaths(folder), folder, Path.Combine(folder, "verpixeld.Wall.dll"), log,
    verbose: args.Any(a => a is "-v" or "--verbose"));
await app.StartAsync();

var addresses = app.Urls.Select(u => u.Replace("[::]", LocalAddress.Get()?.ToString() ?? "localhost"));
Console.WriteLine($"[WEB] verpixeld is at {string.Join(" and ", addresses)}");
await app.WaitForShutdownAsync();
