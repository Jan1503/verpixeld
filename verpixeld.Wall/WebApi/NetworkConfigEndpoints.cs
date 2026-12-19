using System.Text.Json;
using System.Text.Json.Nodes;
using CanvasManagement;
using PixPlane;
using verpixeld.Configuration;
using verpixeld.Hardware;

namespace verpixeld.WebApi;

/// <summary>
///     Live configuration of the network LED panel target (IP / port / pacing / colour depth). Applies to
///     the running <see cref="NetworkMatrixRenderer"/> WITHOUT a restart when that output is active, and
///     always persists to the "Network" section of appsettings.json when requested.
/// </summary>
[LogTag("API")]
public static class NetworkConfigEndpoints
{
    /// <summary>Set when the endpoints are mapped; handlers in helper methods log through it too.</summary>
    private static ILogger Log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public static void MapNetworkConfigEndpoints(this WebApplication app)
    {
        Log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(NetworkConfigEndpoints));
        var renderer = app.Services.GetRequiredService<IMatrixRenderer>();
        var runtime = renderer as OutputRuntime;
        var canvas = app.Services.GetRequiredService<CanvasManager>();
        NetworkMatrixRenderer? Current() =>
            runtime?.As<NetworkMatrixRenderer>() ?? renderer as NetworkMatrixRenderer;

        app.MapGet("/api/settings/network", () =>
        {
            try
            {
                var net = Current();
                var opts = runtime?.Network;
                var size = NetworkWall.Measure(opts?.StreamTargets() ?? []);
                return ApiResponse.Ok(new
                {
                    supported = true,
                    live = net != null,
                    host = net?.Host ?? opts?.Host ?? "",
                    port = net?.Port ?? opts?.Port ?? 7777,
                    targetMbps = net?.TargetMbps ?? opts?.TargetMbps ?? 19,
                    colorBits = net?.ColorBits ?? opts?.ColorBits ?? 14,
                    swapRedBlue = net?.SwapRedBlue ?? opts?.SwapRedBlue ?? false,
                    wallWidth = size.Width,
                    wallHeight = size.Height,
                    panelId = opts?.PanelId ?? "",
                    panels = PanelDtos(net != null ? runtime?.Network.StreamTargets() : opts?.StreamTargets())
                });
            }
            catch (Exception ex) { return ApiResponse.Error(ex); }
        });

        app.MapPost("/api/settings/network", async (HttpContext context) =>
        {
            try
            {
                var net = Current();
                var opts = runtime?.Network;
                var fallbackHost = net?.Host ?? opts?.Host ?? "192.168.1.50";
                var fallbackPort = net?.Port ?? opts?.Port ?? 7777;
                var fallbackMbps = net?.TargetMbps ?? opts?.TargetMbps ?? 19;
                var fallbackBits = net?.ColorBits ?? opts?.ColorBits ?? 14;

                using var reader = new StreamReader(context.Request.Body);
                using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
                var root = doc.RootElement;

                var host = GetString(root, "host", fallbackHost);
                var port = (int)GetDouble(root, "port", fallbackPort);
                var mbps = GetDouble(root, "targetMbps", fallbackMbps);
                var bits = (int)GetDouble(root, "colorBits", fallbackBits);
                var panelId = GetString(root, "panelId", opts?.PanelId ?? "");
                // Neither a list nor an address: only the stream settings change, the panels stay.
                var panels = root.TryGetProperty("panels", out _) || root.TryGetProperty("host", out _)
                    ? ReadPanels(root, host, port, panelId)
                    : opts?.StreamTargets() ?? [];
                await AskForSizes(panels);
                NetworkWall.Normalize(panels);
                var save = !root.TryGetProperty("save", out var s) || s.ValueKind != JsonValueKind.False;

                bool? swap = null;
                if (root.TryGetProperty("swapRedBlue", out var sw) &&
                    (sw.ValueKind == JsonValueKind.True || sw.ValueKind == JsonValueKind.False))
                    swap = sw.GetBoolean();

                if (opts != null && net == null)
                {
                    opts.SetPanels(panels);
                    opts.TargetMbps = mbps;
                    opts.ColorBits = bits;
                    if (swap.HasValue) opts.SwapRedBlue = swap.Value;
                }

                net?.Reconfigure(panels, mbps, bits);
                if (swap.HasValue) net?.SetSwapRedBlue(swap.Value);

                // Without panels the canvas keeps its size: the next one added must not find everything shrunk.
                var wall = panels.Count > 0 ? NetworkWall.Measure(opts?.StreamTargets() ?? panels) : (canvas.Width, canvas.Height);
                if (canvas.Width != wall.Width || canvas.Height != wall.Height)
                    canvas.Resize(wall.Width, wall.Height);
                if (opts != null)
                {
                    opts.WallWidth = wall.Width;
                    opts.WallHeight = wall.Height;
                }
                if (runtime != null)
                {
                    runtime.App.DisplayWidth = wall.Width;
                    runtime.App.DisplayHeight = wall.Height;
                }
                if (save) Persist(net, opts, wall.Width, wall.Height);

                var targets = opts?.StreamTargets() ?? panels;
                var primary = targets.FirstOrDefault();
                Console.WriteLine($"[API] Network display -> {(targets.Count == 0 ? "no panel" : string.Join(", ", targets.Select(p => p.Host + ":" + p.Port)))} " +
                                  $"{bits}-bit {mbps:0.#} Mbit/s save={save}");

                return ApiResponse.Ok(new
                {
                    supported = true,
                    live = net != null,
                    host = primary?.Host ?? "",
                    port = primary?.Port ?? port,
                    targetMbps = mbps,
                    colorBits = bits,
                    swapRedBlue = swap ?? net?.SwapRedBlue ?? opts?.SwapRedBlue ?? false,
                    panelId = primary?.PanelId ?? "",
                    panels = PanelDtos(targets),
                    wallWidth = wall.Width,
                    wallHeight = wall.Height,
                    saved = save
                });
            }
            catch (Exception ex)
            {
                Log.LogError("Error setting network config: {Message}", ex.Message);
                return ApiResponse.Error(ex);
            }
        });

        // Live per-panel numbers: the pacing each stream settled on, what it delivers and what it loses.
        app.MapGet("/api/settings/network/stats", () =>
        {
            try
            {
                var net = Current();
                var cpu = Cpu.Sample();
                return ApiResponse.Ok(new
                {
                    live = net != null,
                    targetMbps = net?.TargetMbps ?? runtime?.Network.TargetMbps ?? 19,
                    cpuPercent = cpu.Percent,
                    threads = Environment.ProcessorCount,
                    busiest = cpu.Top,
                    panels = (net?.PanelStats() ?? []).Select(StatsDto).ToArray()
                });
            }
            catch (Exception ex) { return ApiResponse.Error(ex); }
        });

        // CPU profile of this wall process: where the time goes, per thread and method (2..30 s, default 10).
        app.MapGet("/api/diag/cpu-profile", async (HttpContext context) =>
        {
            var seconds = 10;
            if (context.Request.Query.TryGetValue("seconds", out var sq) && int.TryParse(sq, out var parsed))
                seconds = Math.Clamp(parsed, 2, 30);
            try
            {
                return ApiResponse.Ok(await verpixeld.Services.CpuProfiler.ProfileAsync(seconds, context.RequestAborted));
            }
            catch (InvalidOperationException ex) { return ApiResponse.Fail(ex.Message); }
            catch (Exception ex)
            {
                Log.LogWarning("CPU profile failed: {Message}", ex.Message);
                return ApiResponse.Error(ex);
            }
        });

        // Number on the wall, name and address on the panel itself. Without a host: on every panel of this wall.
        app.MapPost("/api/settings/network/identify", async (HttpContext context) =>
        {
            try
            {
                using var reader = new StreamReader(context.Request.Body);
                using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
                var host = GetString(doc.RootElement, "host", "").Trim();
                var mine = runtime?.Network.StreamTargets() ?? [];
                var hosts = host.Length > 0 ? [host] : mine.Select(p => p.Host).ToList();
                var time = TimeSpan.FromSeconds(host.Length > 0 ? 5 : 15);
                var silent = new List<string>();
                await Task.WhenAll(hosts.Select(async h =>
                {
                    var index = mine.FindIndex(p => string.Equals(p.Host, h, StringComparison.OrdinalIgnoreCase));
                    if (index >= 0 && mine[index] is { } target && Current() is { } net &&
                        net.Show(h, PanelIdentity.Draw(target.PixelWidth, target.PixelHeight, index + 1, target.Name, h), time))
                        return;
                    if (await PanelDiscovery.QueryStatusAsync(h) is not { } found)
                    {
                        lock (silent) silent.Add(h);
                        return;
                    }
                    var (width, height) = PanelIdentity.Size(found);
                    _ = PanelIdentity.ShowAloneAsync(found, PanelIdentity.Draw(width, height, index + 1, found.DisplayName, found.Host), time, Log);
                }));
                return silent.Count > 0
                    ? ApiResponse.Fail($"No answer from {string.Join(", ", silent)}.")
                    : ApiResponse.Ok(new { hosts });
            }
            catch (Exception ex)
            {
                Log.LogWarning("Panel identify: {Message}", ex.Message);
                return ApiResponse.Error(ex);
            }
        });
    }

    private static double GetDouble(JsonElement root, string name, double fallback) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v)
            ? v : fallback;

    private static string GetString(JsonElement root, string name, string fallback) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? fallback : fallback;

    /// <summary>The "panels" list, also when it is empty; without one the single host of older programs.</summary>
    internal static List<NetworkPanelTarget> ReadPanels(JsonElement root, string host, int port, string panelId)
    {
        if (root.TryGetProperty("panels", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            var list = new List<NetworkPanelTarget>();
            foreach (var el in arr.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                var h = GetString(el, "host", "");
                if (string.IsNullOrWhiteSpace(h)) continue;
                var enabled = !el.TryGetProperty("enabled", out var en) || en.ValueKind != JsonValueKind.False;
                list.Add(new NetworkPanelTarget
                {
                    Host = h.Trim(),
                    Port = (int)GetDouble(el, "port", port),
                    PanelId = GetString(el, "panelId", ""),
                    Enabled = enabled,
                    X = (int)GetDouble(el, "x", 0),
                    Y = (int)GetDouble(el, "y", 0),
                    Width = (int)GetDouble(el, "width", 0),
                    Height = (int)GetDouble(el, "height", 0),
                    Rgb = el.TryGetProperty("rgb", out var rgb) && rgb.ValueKind == JsonValueKind.True,
                    Name = GetString(el, "name", "")
                });
            }
            return list;
        }

        return
        [
            new NetworkPanelTarget { Host = host, Port = port, PanelId = panelId, Enabled = true }
        ];
    }

    // A panel typed in by hand, or saved before size and name were stored: ask it. No answer leaves the 256×128 default.
    private static Task AskForSizes(List<NetworkPanelTarget> panels) =>
        Task.WhenAll(panels.Where(p => p.Width <= 0 || p.Height <= 0 || string.IsNullOrEmpty(p.Name)).Select(async p =>
        {
            if (await PanelDiscovery.QueryStatusAsync(p.Host) is { } found) p.Adopt(found);
        }));

    /// <summary>
    ///     CPU time of this wall process as a share of one thread (100 = one full thread), since the last sample,
    ///     and on Linux the busiest threads by name (from /proc/self/task; names are cut to 15 characters).
    ///     Child processes such as ffmpeg are not included.
    /// </summary>
    private static class Cpu
    {
        private const double TicksPerSec = 100;   // USER_HZ on Linux
        private static readonly object Gate = new();
        private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
        private static TimeSpan _lastCpu;
        private static double _lastAt = -1, _percent;
        private static Dictionary<int, (string Name, long Ticks)> _lastTasks = [];
        private static object[] _top = [];

        public static (double Percent, object[] Top) Sample()
        {
            lock (Gate)
            {
                var now = Clock.Elapsed.TotalSeconds;
                if (_lastAt >= 0 && now - _lastAt < 0.5) return (Math.Round(_percent), _top);
                if (_lastAt < 0 || now - _lastAt > 5)
                {
                    // No recent sample to compare with (first call, or nobody polled for a while): the first
                    // answer was 0 % or a long average. Take a fresh baseline and measure a short window.
                    _lastCpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
                    _lastTasks = ReadTasks();
                    _lastAt = Clock.Elapsed.TotalSeconds;
                    Thread.Sleep(300);
                    now = Clock.Elapsed.TotalSeconds;
                }
                var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
                var tasks = ReadTasks();
                if (_lastAt >= 0)
                {
                    var span = now - _lastAt;
                    _percent = (cpu - _lastCpu).TotalSeconds / span * 100.0;
                    _top = tasks
                        .Select(t => (t.Value.Name, Ticks: t.Value.Ticks - (_lastTasks.TryGetValue(t.Key, out var old) ? old.Ticks : t.Value.Ticks)))
                        .GroupBy(t => t.Name)
                        .Select(g => (Name: g.Key, Count: g.Count(), Percent: g.Sum(t => t.Ticks) / TicksPerSec / span * 100.0))
                        .Where(g => g.Percent >= 1)
                        .OrderByDescending(g => g.Percent)
                        .Take(8)
                        .Select(g => (object)new { name = g.Name, count = g.Count, percent = Math.Round(g.Percent) })
                        .ToArray();
                }
                _lastCpu = cpu;
                _lastTasks = tasks;
                _lastAt = now;
                return (Math.Round(_percent), _top);
            }
        }

        private static Dictionary<int, (string Name, long Ticks)> ReadTasks()
        {
            var result = new Dictionary<int, (string, long)>();
            if (!OperatingSystem.IsLinux()) return result;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories("/proc/self/task"))
                {
                    try
                    {
                        // pid (comm) state ppid ... field 14 utime, 15 stime; comm may hold spaces and ')'
                        var stat = File.ReadAllText(Path.Combine(dir, "stat"));
                        var open = stat.IndexOf('(');
                        var close = stat.LastIndexOf(')');
                        if (open < 0 || close < open) continue;
                        var f = stat[(close + 2)..].Split(' ');
                        if (f.Length < 13) continue;
                        result[int.Parse(Path.GetFileName(dir))] = (stat[(open + 1)..close], long.Parse(f[11]) + long.Parse(f[12]));
                    }
                    catch (Exception) { }   // a thread that just ended
                }
            }
            catch (Exception) { }
            return result;
        }
    }

    private static double R(double v, int digits = 1) => Math.Round(v, digits);
    private static double? R(double? v, int digits = 1) => v is { } x ? Math.Round(x, digits) : null;

    internal static object StatsDto(PanelLiveStats p) => new
    {
        host = p.Host,
        port = p.Port,
        rgb = p.Rgb,
        online = p.Send?.Online,
        pacingMbps = R(p.Send?.PacingMbps),
        ceilingMbps = R(p.Send?.CeilingMbps),
        maxMbps = R(p.Send?.MaxMbps),
        flowControl = p.Send?.FlowControl ?? false,
        sleepPacing = p.Send?.SleepPacing ?? false,
        sentMbps = R(p.Send?.SentMbps ?? 0),
        fps = R(p.Send?.Fps ?? 0),
        unchangedFps = R(p.Send?.UnchangedFps ?? 0),
        keyFps = R(p.Send?.KeyFps ?? 0),
        sourceFps = R(p.SourceFps),
        ackRttMs = R(p.Send?.AckRttMs),
        ackRttMaxMs = R(p.Send?.AckRttMaxMs),
        lossesPerSec = R(p.Send?.LossesPerSec ?? 0, 2),
        skippedPerSec = R(p.SkippedPerSec),
        packMs = R(p.Send?.PackMs),
        sendMs = R(p.Send?.SendMs),
        ackWaitMs = R(p.Send?.AckWaitMs),
        idleMs = R(p.IdleMs),
        acks = p.Send?.Acks ?? 0,
        ackTimeouts = p.Send?.AckTimeouts ?? 0,
        keyRequests = p.Send?.KeyRequests ?? 0,
        unchanged = p.Send?.Unchanged ?? 0,
        frames = p.Send?.Frames ?? 0,
        skipped = p.Skipped
    };

    internal static object[] PanelDtos(IEnumerable<NetworkPanelTarget>? panels) =>
        (panels ?? []).Select(p => new
        {
            host = p.Host,
            port = p.Port,
            panelId = p.PanelId,
            enabled = p.Enabled,
            x = p.X,
            y = p.Y,
            width = p.Width,
            height = p.Height,
            rgb = p.Rgb,
            name = p.Name
        }).ToArray();

    internal static JsonArray PanelsNode(IEnumerable<NetworkPanelTarget> panels)
    {
        var arr = new JsonArray();
        foreach (var p in panels)
        {
            arr.Add(new JsonObject
            {
                ["Host"] = p.Host,
                ["Port"] = p.Port,
                ["PanelId"] = p.PanelId ?? "",
                ["Enabled"] = p.Enabled,
                ["X"] = p.X,
                ["Y"] = p.Y,
                ["Width"] = p.Width,
                ["Height"] = p.Height,
                ["Rgb"] = p.Rgb,
                ["Name"] = p.Name ?? ""
            });
        }
        return arr;
    }

    private static void Persist(NetworkMatrixRenderer? net, NetworkOptions? opts, int wallWidth, int wallHeight)
    {
        var targets = opts?.StreamTargets() ?? [];
        var host = targets.FirstOrDefault()?.Host ?? "";
        OutputSettingsEndpoints.PersistSection("Network", new Dictionary<string, JsonNode?>
        {
            ["Host"] = host,
            ["Port"] = targets.FirstOrDefault()?.Port ?? net?.Port ?? opts?.Port ?? 7777,
            ["TargetMbps"] = net?.TargetMbps ?? opts?.TargetMbps ?? 19,
            ["ColorBits"] = net?.ColorBits ?? opts?.ColorBits ?? 14,
            ["SwapRedBlue"] = net?.SwapRedBlue ?? opts?.SwapRedBlue ?? false,
            ["PanelId"] = targets.FirstOrDefault()?.PanelId ?? "",
            ["WallWidth"] = wallWidth,
            ["WallHeight"] = wallHeight,
            ["Panels"] = PanelsNode(targets)
        });
        OutputSettingsEndpoints.PersistSection("App", new Dictionary<string, JsonNode?>
        {
            ["DisplayWidth"] = wallWidth,
            ["DisplayHeight"] = wallHeight
        });
    }
}
