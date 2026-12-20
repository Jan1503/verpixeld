using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CanvasManagement.Interfaces;

namespace verpixeld.Services;

/// <summary>
///     Hands what the Home Assistant client receives on to <see cref="HomeAssistantBridge" />, where the
///     extensions on the wall read it, and fetches what they ask for: the history of graphs, dashboards, forecasts.
/// </summary>
[LogTag("HA")]
public sealed partial class HaBridgeFeed : BackgroundService
{
    private static readonly TimeSpan ForecastEvery = TimeSpan.FromMinutes(30);

    private readonly HomeAssistantService _ha;
    private readonly ILogger<HaBridgeFeed> _log;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly ConcurrentDictionary<string, bool> _stale = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string, string), DateTime> _forecasts = [];
    private readonly ConcurrentDictionary<string, bool> _viewsStale = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _listStale = true;

    public HaBridgeFeed(HomeAssistantService ha, ILogger<HaBridgeFeed> log)
    {
        _ha = ha;
        _log = log;
        _ha.ConnectedChanged += connected =>
        {
            HomeAssistantBridge.Connected = connected;
            if (!connected) return;
            // Anything may have changed while the connection was away.
            foreach (var path in HomeAssistantBridge.WantedDashboards()) _stale[path] = true;
            _listStale = true;
            Wake();
        };
        _ha.DashboardChanged += path =>
        {
            if (path == null) _listStale = true;
            else _stale[path == "lovelace" ? "" : path] = _viewsStale[path == "lovelace" ? "" : path] = true;
            Wake();
        };
        _ha.RegistryChanged += () => HomeAssistantBridge.Precisions = _ha.Registry.Entities.Values.Where(e => e.Decimals != null)
            .ToDictionary(e => e.EntityId, e => e.Decimals!.Value, StringComparer.OrdinalIgnoreCase);
        HomeAssistantBridge.Requested += Wake;
        _ha.Cleared += HomeAssistantBridge.Clear;
        _ha.EntityStored += Store;
        _ha.NotificationReceived += (title, message, id) => HomeAssistantBridge.RaiseNotification(title, message, id);
    }

    private void Wake()
    {
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* it is awake already */ }
    }

    public override void Dispose()
    {
        HomeAssistantBridge.Requested -= Wake;
        base.Dispose();
    }

    private static void Store(HaState s)
    {
        HomeAssistantBridge.Set(s.EntityId, s.State, s.Unit, s.FriendlyName, s.Icon, s.DeviceClass, s.LastChangedUtc);
        HomeAssistantBridge.SetExtra(s.EntityId, new Dictionary<string, string>(s.Attributes, StringComparer.OrdinalIgnoreCase));
        // Numeric samples are only kept for entities a graph is watching.
        if (double.TryParse(s.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            HomeAssistantBridge.AddSample(s.EntityId, number, s.LastChangedUtc ?? DateTime.UtcNow);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (_ha.Connected)
                try
                {
                    await LoadDashboardsAsync();
                    await LoadForecastsAsync();
                    await LoadHistoryAsync(ct);
                    await LoadViewsAsync();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.LogWarning("Could not be read: {Message}", ex.Message);
                }
            // At once when an extension asks for something, else now and then for what failed.
            await _wake.WaitAsync(TimeSpan.FromSeconds(15), ct);
        }
    }

    private async Task LoadDashboardsAsync()
    {
        if (_listStale)
        {
            _listStale = false;
            HomeAssistantBridge.Language = await _ha.LanguageAsync() ?? HomeAssistantBridge.Language;
            HomeAssistantBridge.Dashboards = (await _ha.DashboardsAsync()).Select(d => new HaDashboardInfo(d.Path, d.Title)).ToArray();
            foreach (var d in HomeAssistantBridge.Dashboards) _viewsStale[d.Path] = true;
        }
        foreach (var path in HomeAssistantBridge.WantedDashboards())
        {
            if (HomeAssistantBridge.Dashboard(path) is { } has && !_stale.ContainsKey(path)) continue;
            _stale.TryRemove(path, out _);
            var (json, error) = await _ha.DashboardAsync(path);
            // Lost on the way: what is on the wall stays there, and the next connection reads it again.
            if (!_ha.Connected) return;
            HomeAssistantBridge.SetDashboard(path, json, error);
            _log.LogInformation("Dashboard {Path}: {Result}", path.Length == 0 ? "(default)" : path, error ?? $"{json!.Length} characters");
        }
    }

    /// <summary>The views of all dashboards, for lists to pick from. Last, as nothing on the wall waits for them.</summary>
    private async Task LoadViewsAsync()
    {
        if (_viewsStale.IsEmpty) return;
        var known = HomeAssistantBridge.Dashboards.Select(d => d.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var views = HomeAssistantBridge.DashboardViews.Where(v => known.Contains(v.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase);
        foreach (var path in _viewsStale.Keys)
        {
            _viewsStale.TryRemove(path, out _);
            if (!known.Contains(path)) continue;
            var (json, _) = await _ha.DashboardAsync(path, quiet: true);
            if (!_ha.Connected) return;
            views[path] = json == null ? [] : ViewsOf(json);
        }
        HomeAssistantBridge.DashboardViews = views;
    }

    /// <summary>Views that show something: not those that only open from another, nor those of nothing but a camera or a web page.</summary>
    internal static IReadOnlyList<HaViewInfo> ViewsOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        static JsonElement[] Items(JsonElement of, string key) =>
            of.ValueKind == JsonValueKind.Object && of.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToArray() : [];
        static string? Text(JsonElement of, string key) =>
            of.TryGetProperty(key, out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } text ? text : null;

        // Counted as the extension does.
        return Items(doc.RootElement, "views")
            .Where(v => v.ValueKind == JsonValueKind.Object && !(v.TryGetProperty("subview", out var sub) && sub.ValueKind == JsonValueKind.True) &&
                        (Items(v, "cards").Length > 0 || Items(v, "sections").Any(s => Items(s, "cards").Length > 0)))
            .Select((v, i) => (Json: v, Number: (i + 1).ToString(CultureInfo.InvariantCulture)))
            .Where(v => Drawable().IsMatch(v.Json.GetRawText()))
            .Select(v => new HaViewInfo(Text(v.Json, "title") ?? Text(v.Json, "path") ?? v.Number, Text(v.Json, "path") ?? Text(v.Json, "title") ?? v.Number))
            .ToArray();
    }

    [GeneratedRegex(@"""entit(y|ies)""\s*:|""type""\s*:\s*""(clock|markdown)""")]
    private static partial Regex Drawable();

    private async Task LoadForecastsAsync()
    {
        foreach (var wanted in HomeAssistantBridge.WantedForecasts())
        {
            if (_forecasts.TryGetValue(wanted, out var at) && DateTime.UtcNow - at < ForecastEvery &&
                HomeAssistantBridge.Forecast(wanted.Entity, wanted.Type).Count > 0) continue;
            // Where there is none, not every few seconds again.
            if (_forecasts.TryGetValue(wanted, out at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(2)) continue;
            _forecasts[wanted] = DateTime.UtcNow;
            if (await _ha.ForecastAsync(wanted.Entity, wanted.Type) is { } items)
                HomeAssistantBridge.SetForecast(wanted.Entity, wanted.Type, items.Select(f => new HaForecast(f.Utc, f.Condition, f.Temperature, f.Low)).ToArray());
        }
    }

    /// <summary>Gives graphs real depth at once and after a restart; live samples are appended in between.</summary>
    private async Task LoadHistoryAsync(CancellationToken ct)
    {
        foreach (var id in HomeAssistantBridge.GetUnseededWatched())
        {
            // Marked first: a graph that wants more hours meanwhile is asked for again.
            HomeAssistantBridge.MarkSeeded(id);
            var samples = await _ha.HistoryAsync(id, HomeAssistantBridge.HistoryHours(id), ct);
            // Also after a failure it stays marked, so Home Assistant is not asked again and again; live samples still come in.
            if (samples is { Count: > 0 }) HomeAssistantBridge.SeedHistory(id, samples.Select(x => new HaSample(x.Utc, x.Value)));
            if (samples != null) _log.LogInformation("Seeded {Count} history points for {EntityId}", samples.Count, id);
        }
    }
}
