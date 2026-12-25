using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace verpixeld.Common;

/// <summary>
///     Maintains a live connection to Home Assistant over its WebSocket API and keeps every entity's state in
///     <see cref="States" />. Authenticates with a long-lived token, pulls an initial snapshot (get_states) and
///     then follows state_changed events. Reconnects automatically with backoff. It does not know who uses the
///     values: walls hand them on to their extensions.
/// </summary>
[LogTag("HA")]
public sealed class HomeAssistantService
{
    private readonly ILogger<HomeAssistantService> _log;

    private const int IdGetStates = 1;
    private const int IdSubEvents = 2;
    private const int IdSubPersistent = 3;
    private const int IdSubRegistry = 4;   // and the next three
    private const int IdSubDashboards = 8; // and the next one
    private const int IdSubMqtt = 10;      // and one more for each further topic

    private readonly object _optionsLock = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private HomeAssistantOptions _options;
    private CancellationTokenSource? _cts;
    private HttpClient? _http;
    private Task? _loop;
    private ClientWebSocket? _ws;
    private int _nextId = 100;
    private readonly IReadOnlyList<string> _mqttTopics;
    private long _lastMessage;   // Environment.TickCount64 of the last message from Home Assistant

    // A connection that died without a close (Home Assistant restarted, a NAT entry expired) stays "open" here
    // and the values on the wall stand still. A ping every 20 s must be answered; 60 s of silence ends it.
    internal TimeSpan PingEvery { get; init; } = TimeSpan.FromSeconds(20);
    internal TimeSpan SilentLimit { get; init; } = TimeSpan.FromSeconds(60);
    internal TimeSpan LoginLimit { get; init; } = TimeSpan.FromSeconds(30);
    private volatile bool _mqttResultSeen;

    // Commands that wait for their answer (RequestAsync): id -> the whole "result" message.
    private readonly ConcurrentDictionary<int, TaskCompletionSource<string?>> _pending = new();
    private int _registryLoad;

    /// <summary>True when HA accepted <c>mqtt/subscribe</c> (MQTT integration is loaded).</summary>
    public bool MqttAvailable { get; private set; }

    /// <summary>Areas, floors and which area each entity is in; empty until the first load after connecting.</summary>
    public HaRegistry Registry { get; private set; } = HaRegistry.Empty;

    /// <summary>Raised when the registry (areas, floors, devices, entities) was loaded again.</summary>
    public event Action? RegistryChanged;

    /// <summary>A live state change from HA: entity id, the old state (null when new), the new state.</summary>
    public event Action<string, string?, string>? StateChanged;

    /// <summary>Fired once per connection after the MQTT subscribe result (or a short timeout).</summary>
    public event Action? DeviceChannelReady;

    /// <summary>The cards of a dashboard were saved: its path, empty for the default one; null when the list of dashboards changed.</summary>
    public event Action<string?>? DashboardChanged;

    /// <summary>MQTT messages from <c>mqtt/subscribe</c> (topic, payload).</summary>
    public event Action<string, string>? MqttMessage;

    /// <summary>Settings were applied that need no new connection (toast style, device exposure).</summary>
    public event Action? SettingsChanged;

    /// <summary>The connection is up (true) or gone.</summary>
    public event Action<bool>? ConnectedChanged;

    /// <summary>An entity was stored: from the first snapshot or a live change.</summary>
    public event Action<HaState>? EntityStored;

    /// <summary>The client was stopped and all states are gone.</summary>
    public event Action? Cleared;

    /// <summary>A persistent notification that came in live: title, message, id.</summary>
    public event Action<string, string, string?>? NotificationReceived;

    /// <summary>The last known state of every entity.</summary>
    public HaStates States { get; } = new();

    public bool Connected { get; private set; }

    /// <param name="mqttTopics">MQTT topics to follow; their messages arrive as <see cref="MqttMessage" />.</param>
    public HomeAssistantService(HomeAssistantOptions options, IReadOnlyList<string> mqttTopics,
        ILogger<HomeAssistantService> log)
    {
        _log = log;
        _options = options;
        _mqttTopics = mqttTopics;
    }

    private void SetConnected(bool connected)
    {
        if (Connected == connected) return;
        Connected = connected;
        ConnectedChanged?.Invoke(connected);
    }

    public void Start()
    {
        HomeAssistantOptions options;
        lock (_optionsLock) options = Clone(_options);

        if (!options.Enabled)
        {
            _log.LogInformation("Disabled (set HomeAssistant:Enabled = true to enable)");
            return;
        }

        if (string.IsNullOrWhiteSpace(options.Token))
        {
            _log.LogInformation("No token configured — skipping Home Assistant connection");
            return;
        }

        _cts = new CancellationTokenSource();

        // REST client for History API seeding (token in the Authorization header; tolerate self-signed certs).
        _http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
        {
            BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/")
        };
        _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {options.Token}");

        _loop = Task.Run(() => RunAsync(_cts.Token));
        _log.LogInformation("Home Assistant client starting ({BaseUrl})", options.BaseUrl);
    }

    /// <summary>Live snapshot for the settings UI (token included so it can be edited).</summary>
    public HomeAssistantOptions Snapshot()
    {
        lock (_optionsLock) return Clone(_options);
    }

    /// <summary>
    ///     Apply settings. Reconnects only when connection fields change; toast style is live.
    /// </summary>
    /// <returns>True when the WebSocket was restarted.</returns>
    public bool Apply(HomeAssistantOptions next)
    {
        bool reconnect;
        lock (_optionsLock)
        {
            var url = string.IsNullOrWhiteSpace(next.BaseUrl) ? _options.BaseUrl : next.BaseUrl.Trim();
            var token = next.Token ?? "";
            reconnect = next.Enabled != _options.Enabled
                        || !string.Equals(url, _options.BaseUrl, StringComparison.Ordinal)
                        || !string.Equals(token, _options.Token, StringComparison.Ordinal);
            _options.Enabled = next.Enabled;
            _options.BaseUrl = url;
            _options.Token = token;
            _options.Toast = (next.Toast ?? new HomeAssistantToastOptions()).Clone();
            _options.ExposeDevice = next.ExposeDevice;
        }

        if (reconnect)
        {
            Stop();
            Start();
        }
        else
        {
            SettingsChanged?.Invoke();
        }

        return reconnect;
    }

    private static HomeAssistantOptions Clone(HomeAssistantOptions o) => new()
    {
        Enabled = o.Enabled,
        BaseUrl = o.BaseUrl,
        Token = o.Token,
        Toast = (o.Toast ?? new HomeAssistantToastOptions()).Clone(),
        ExposeDevice = o.ExposeDevice
    };

    public void Stop()
    {
        try
        {
            _cts?.Cancel();
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // ignore
        }
        finally
        {
            _http?.Dispose();
            _http = null;
            _ws = null;
            MqttAvailable = false;
            SetConnected(false);
            States.Clear();
            Cleared?.Invoke();
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var wsUrl = BuildWebSocketUrl(_options.BaseUrl);
        var backoffSeconds = 2;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                bool loggedIn;
                using var ws = new ClientWebSocket();
                // The ping only watches a connection that is up; until then this limit does.
                using (var login = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    login.CancelAfter(LoginLimit);
                    await ws.ConnectAsync(new Uri(wsUrl), login.Token);
                    loggedIn = await AuthenticateAsync(ws, login.Token);
                }

                if (!loggedIn)
                {
                    _log.LogError("Authentication failed — check the token. Retrying in 30s.");
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                    continue;
                }

                _ws = ws;
                _mqttResultSeen = false;
                MqttAvailable = false;

                await SendAsync(ws, new { id = IdGetStates, type = "get_states" }, ct);
                await SendAsync(ws, new { id = IdSubEvents, type = "subscribe_events", event_type = "state_changed" }, ct);
                await SendAsync(ws, new { id = IdSubPersistent, type = "persistent_notification/subscribe" }, ct);
                // In the order of their ids: Home Assistant refuses a command whose id is lower than the last one.
                // Renamed rooms and moved devices show on the panel without a restart.
                foreach (var (i, ev) in new[] { "area_registry_updated", "floor_registry_updated", "device_registry_updated",
                             "entity_registry_updated" }.Select((e, i) => (i, e)))
                    await SendAsync(ws, new { id = IdSubRegistry + i, type = "subscribe_events", event_type = ev }, ct);
                // Cards were saved, or a dashboard came or went.
                await SendAsync(ws, new { id = IdSubDashboards, type = "subscribe_events", event_type = "lovelace_updated" }, ct);
                await SendAsync(ws, new { id = IdSubDashboards + 1, type = "subscribe_events", event_type = "panels_updated" }, ct);
                for (var i = 0; i < _mqttTopics.Count; i++)
                    await SendAsync(ws, new { id = IdSubMqtt + i, type = "mqtt/subscribe", topic = _mqttTopics[i] }, ct);
                if (_mqttTopics.Count > 0) _ = WatchMqttSubscribeAsync(ct);
                _ = LoadRegistrySoonAsync(TimeSpan.FromSeconds(1), ct);

                _log.LogInformation("Connected (states + persistent notifications + MQTT device)");
                SetConnected(true);
                backoffSeconds = 2;

                using var watch = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var keepAlive = KeepAliveAsync(ws, watch.Token);
                try
                {
                    await ReceiveLoopAsync(ws, ct);
                }
                finally
                {
                    watch.Cancel();
                    await keepAlive;
                }
            }
            // Only when it is told to stop: ws.Abort() of the ping and the limit of the login end up here as
            // an OperationCanceledException too, and after those it has to connect again.
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                var hint = wsUrl.Contains(".local", StringComparison.OrdinalIgnoreCase)
                    ? " Docker cannot resolve .local (mDNS). Use the Home Assistant LAN IP, e.g. http://192.168.10.20:8123"
                    : "";
                _log.LogError("Connection error: {Message}.{Hint}", ex.Message, hint);
            }

            SetConnected(false);
            MqttAvailable = false;
            _ws = null;
            FailPending();
            if (ct.IsCancellationRequested) break;

            await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct).ContinueWith(_ => { }, ct);
            backoffSeconds = Math.Min(backoffSeconds * 2, 30); // exponential backoff up to 30s
        }
    }

    /// <summary>The numeric values of an entity over the last hours, from the history API. Null when that failed.</summary>
    public async Task<IReadOnlyList<(DateTime Utc, double Value)>?> HistoryAsync(string entityId, int hours, CancellationToken ct)
    {
        var http = _http;
        if (http == null) return null;
        try
        {
            var start = DateTime.UtcNow.AddHours(-hours).ToString("o", CultureInfo.InvariantCulture);
            return ParseHistory(await http.GetStringAsync($"api/history/period/{Uri.EscapeDataString(start)}" +
                $"?filter_entity_id={Uri.EscapeDataString(entityId)}&no_attributes", ct));
        }
        catch (Exception ex)
        {
            _log.LogError("history fetch failed for {EntityId}: {Message}", entityId, ex.Message);
            return null;
        }
    }

    private static List<(DateTime Utc, double Value)> ParseHistory(string json)
    {
        var result = new List<(DateTime, double)>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0) return result;

        foreach (var st in root[0].EnumerateArray())
        {
            if (!st.TryGetProperty("state", out var sv)) continue;
            if (!double.TryParse(sv.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                continue;

            var ts = DateTime.UtcNow;
            if (st.TryGetProperty("last_changed", out var lc) && lc.ValueKind == JsonValueKind.String)
            {
                if (lc.TryGetDateTime(out var dt)) ts = dt.ToUniversalTime();
                else if (DateTimeOffset.TryParse(lc.GetString(), CultureInfo.InvariantCulture,
                             DateTimeStyles.AssumeUniversal, out var dto)) ts = dto.UtcDateTime;
            }

            result.Add((ts, num));
        }

        return result;
    }

    // ---- commands with an answer ----------------------------------------------------------------

    /// <summary>
    ///     Sends a command (any object; its "id" is set here) and waits for HA's "result" message, whole.
    ///     Null when not connected, on a timeout or when the connection drops.
    /// </summary>
    public async Task<string?> RequestAsync(object command, TimeSpan timeout)
    {
        var ws = _ws;
        var ct = _cts?.Token ?? CancellationToken.None;
        if (ws is not { State: WebSocketState.Open } || ct.IsCancellationRequested) return null;
        var id = Interlocked.Increment(ref _nextId);
        var node = JsonSerializer.SerializeToNode(command)!.AsObject();
        node["id"] = id;
        var waiter = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiter;
        try
        {
            await SendAsync(ws, node, ct);
            var done = await Task.WhenAny(waiter.Task, Task.Delay(timeout, ct));
            return done == waiter.Task ? waiter.Task.Result : null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    // ---- dashboards -----------------------------------------------------------------------------

    /// <summary>Language of Home Assistant, such as "de"; null when it did not answer.</summary>
    public async Task<string?> LanguageAsync()
    {
        using var answer = await AskAsync(new { type = "get_config" });
        return answer == null ? null : ReadAttr(answer.RootElement.GetProperty("result"), "language");
    }

    /// <summary>The dashboards with their paths and titles; the default one has an empty path.</summary>
    public async Task<IReadOnlyList<(string Path, string Title)>> DashboardsAsync()
    {
        var found = new List<(string, string)> { ("", "Overview") };
        using var answer = await AskAsync(new { type = "lovelace/dashboards/list" });
        if (answer?.RootElement.GetProperty("result") is { ValueKind: JsonValueKind.Array } list)
            foreach (var d in list.EnumerateArray())
                if (ReadAttr(d, "url_path") is { Length: > 0 } path && path != "lovelace")
                    found.Add((path, ReadAttr(d, "title") is { Length: > 0 } title ? title : path));
        return found;
    }

    /// <summary>The cards of a dashboard as JSON, or why there are none.</summary>
    /// <param name="quiet">Nobody waits for this one, so that it has no cards is not worth a line in the log.</param>
    public async Task<(string? Json, string? Error)> DashboardAsync(string path, bool quiet = false)
    {
        var answer = await RequestAsync(new { type = "lovelace/config", url_path = path.Length == 0 ? null : path, force = false }, TimeSpan.FromSeconds(15));
        if (answer == null) return (null, "Home Assistant does not answer");
        using var doc = JsonDocument.Parse(answer);
        if (Succeeded(doc.RootElement))
            return doc.RootElement.TryGetProperty("result", out var cards) && cards.ValueKind == JsonValueKind.Object
                ? cards.TryGetProperty("strategy", out _) ? (null, "Home Assistant makes this dashboard by itself; take control of it first") : (cards.GetRawText(), null)
                : (null, "This dashboard is empty");
        var error = doc.RootElement.TryGetProperty("error", out var e) ? e : default;
        var code = error.ValueKind == JsonValueKind.Object ? ReadAttr(error, "code") : null;
        if (!quiet) _log.LogWarning("Dashboard {Path}: {Error}", path.Length == 0 ? "(default)" : path, error.ToString());
        return (null, code == "config_not_found"
            ? path.Length == 0 ? "The default dashboard has no cards of its own; make a dashboard for the wall" : $"No dashboard \"{path}\", or no cards on it"
            : (error.ValueKind == JsonValueKind.Object ? ReadAttr(error, "message") : null) ?? "Home Assistant refused the dashboard");
    }

    /// <summary>The weather to come, as Home Assistant gives it; null when it has none.</summary>
    public async Task<IReadOnlyList<(DateTime Utc, string Condition, double? Temperature, double? Low)>?> ForecastAsync(string entityId, string kind)
    {
        using var answer = await AskAsync(new
        {
            type = "call_service", domain = "weather", service = "get_forecasts", service_data = new { type = kind },
            target = new { entity_id = entityId }, return_response = true
        });
        if (answer == null || !answer.RootElement.GetProperty("result").TryGetProperty("response", out var response) ||
            response.ValueKind != JsonValueKind.Object || !response.TryGetProperty(entityId, out var of) ||
            !of.TryGetProperty("forecast", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        static double? Number(JsonElement o, string key) => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        return list.EnumerateArray()
            .Where(f => DateTimeOffset.TryParse(ReadAttr(f, "datetime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
            .Select(f => (DateTimeOffset.Parse(ReadAttr(f, "datetime")!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).UtcDateTime,
                ReadAttr(f, "condition") ?? "", Number(f, "temperature"), Number(f, "templow"))).ToArray();
    }

    // ---- energy ---------------------------------------------------------------------------------

    /// <summary>What the energy dashboard is made of, nothing if it was never set up; null when there was no answer.</summary>
    public async Task<HaEnergyPrefs?> EnergyPrefsAsync()
    {
        var answer = await RequestAsync(new { type = "energy/get_prefs" }, TimeSpan.FromSeconds(15));
        if (answer == null) return null;
        using var doc = JsonDocument.Parse(answer);
        if (Succeeded(doc.RootElement)) return doc.RootElement.TryGetProperty("result", out var result) ? HaEnergyPrefs.Parse(result) : HaEnergyPrefs.None;
        // Only "not found" means it was never set up; while Home Assistant starts, the command itself is still unknown.
        return doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
               error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String && code.GetString() == "not_found"
            ? HaEnergyPrefs.None : null;
    }

    /// <summary>kWh by statistic for each hour of today, in local time; null when there was no answer.</summary>
    public async Task<Dictionary<string, double[]>?> EnergyTodayAsync(IReadOnlyCollection<string> statistics)
    {
        var found = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        // Those of five minutes are there at once; what comes from outside, such as a supplier, only has hours.
        foreach (var period in new[] { "5minute", "hour" })
        {
            var missing = statistics.Where(s => !found.ContainsKey(s)).ToArray();
            if (missing.Length == 0) break;
            using var answer = await AskAsync(new
            {
                type = "recorder/statistics_during_period", start_time = new DateTimeOffset(DateTime.Today).ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                statistic_ids = missing, period, types = new[] { "change" }, units = new { energy = "kWh" }
            });
            if (answer == null) return null;
            if (answer.RootElement.GetProperty("result") is not { ValueKind: JsonValueKind.Object } result) continue;
            foreach (var statistic in result.EnumerateObject())
            {
                if (statistic.Value.ValueKind != JsonValueKind.Array || statistic.Value.GetArrayLength() == 0) continue;
                var hours = found[statistic.Name] = new double[24];
                foreach (var row in statistic.Value.EnumerateArray())
                    if (row.TryGetProperty("start", out var at) && at.ValueKind == JsonValueKind.Number &&
                        row.TryGetProperty("change", out var change) && change.ValueKind == JsonValueKind.Number)
                        hours[DateTimeOffset.FromUnixTimeMilliseconds((long)at.GetDouble()).LocalDateTime.Hour] += change.GetDouble();
            }
        }
        return found;
    }

    /// <summary>The answer to a command if Home Assistant accepted it and it has a result.</summary>
    private async Task<JsonDocument?> AskAsync(object command)
    {
        var answer = await RequestAsync(command, TimeSpan.FromSeconds(15));
        if (answer == null) return null;
        var doc = JsonDocument.Parse(answer);
        if (Succeeded(doc.RootElement) && doc.RootElement.TryGetProperty("result", out var result) &&
            result.ValueKind is JsonValueKind.Object or JsonValueKind.Array) return doc;
        doc.Dispose();
        return null;
    }

    private static bool Succeeded(JsonElement answer) => answer.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True;

    private void FailPending()
    {
        foreach (var id in _pending.Keys)
            if (_pending.TryRemove(id, out var w)) w.TrySetResult(null);
    }

    /// <summary>Calls a service on one entity. True when HA reported success.</summary>
    public async Task<bool> CallServiceAsync(string domain, string service, string entityId,
        IDictionary<string, object?>? data = null)
    {
        var serviceData = new Dictionary<string, object?>(data ?? new Dictionary<string, object?>());
        var answer = await RequestAsync(new
        {
            type = "call_service",
            domain,
            service,
            service_data = serviceData,
            target = new { entity_id = entityId }
        }, TimeSpan.FromSeconds(8));
        if (answer == null) return false;
        using var doc = JsonDocument.Parse(answer);
        var ok = doc.RootElement.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
        if (!ok)
            _log.LogWarning("{Domain}.{Service} on {Entity}: {Error}", domain, service, entityId,
                doc.RootElement.TryGetProperty("error", out var e) ? e.ToString() : "?");
        return ok;
    }

    /// <summary>A camera's current picture (JPEG as HA gives it), or null.</summary>
    public async Task<byte[]?> CameraImageAsync(string entityId, CancellationToken ct)
    {
        var http = _http;
        if (http == null) return null;
        try
        {
            using var resp = await http.GetAsync($"api/camera_proxy/{Uri.EscapeDataString(entityId)}", ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsByteArrayAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _log.LogDebug("camera {Entity}: {Message}", entityId, ex.Message);
            return null;
        }
    }

    // ---- registry (areas, floors, devices, entities) -------------------------------------------

    /// <summary>Loads the registry after a short wait; several triggers in that time load it once.</summary>
    private async Task LoadRegistrySoonAsync(TimeSpan delay, CancellationToken ct)
    {
        var mine = Interlocked.Increment(ref _registryLoad);
        try { await Task.Delay(delay, ct); }
        catch (OperationCanceledException) { return; }
        if (mine != Volatile.Read(ref _registryLoad)) return;
        try
        {
            var timeout = TimeSpan.FromSeconds(20);
            var areas = await RequestAsync(new { type = "config/area_registry/list" }, timeout);
            var floors = await RequestAsync(new { type = "config/floor_registry/list" }, timeout);
            var devices = await RequestAsync(new { type = "config/device_registry/list" }, timeout);
            var entities = await RequestAsync(new { type = "config/entity_registry/list" }, timeout);
            if (areas == null || devices == null || entities == null)
            {
                _log.LogWarning("Registry not loaded (no answer)");
                return;
            }
            Registry = HaRegistry.Parse(areas, floors, devices, entities);
            _log.LogInformation("Registry: {Areas} areas, {Floors} floors, {Entities} entities",
                Registry.Areas.Count, Registry.Floors.Count, Registry.Entities.Count);
            RegistryChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _log.LogWarning("Registry: {Message}", ex.Message);
        }
    }

    public async Task PublishMqttAsync(string topic, string payload, bool retain = false)
    {
        var ws = _ws;
        var ct = _cts?.Token ?? CancellationToken.None;
        if (ws is not { State: WebSocketState.Open } || ct.IsCancellationRequested) return;
        var id = Interlocked.Increment(ref _nextId);
        // mqtt/subscribe exists as a websocket command; mqtt/publish does not on many HA versions
        // (unknown_command). Publishing goes through the mqtt.publish service instead.
        await SendAsync(ws, new
        {
            id,
            type = "call_service",
            domain = "mqtt",
            service = "publish",
            service_data = new
            {
                topic,
                payload,
                qos = 0,
                retain
            }
        }, ct);
    }

    private async Task WatchMqttSubscribeAsync(CancellationToken ct)
    {
        try { await Task.Delay(2500, ct); }
        catch (OperationCanceledException) { return; }
        if (_mqttResultSeen) return;
        MqttAvailable = false;
        _log.LogInformation("MQTT subscribe timed out — enable the MQTT integration in Home Assistant to expose the wall as a device");
        try { DeviceChannelReady?.Invoke(); }
        catch (Exception ex) { _log.LogWarning("DeviceChannelReady: {Message}", ex.Message); }
    }

    private void NoteMqttResult(bool ok)
    {
        if (_mqttResultSeen) return;
        _mqttResultSeen = true;
        MqttAvailable = ok;
        Console.WriteLine(ok
            ? "[HA] MQTT device channel ready"
            : "[HA] MQTT not available (add the Mosquitto addon / MQTT integration — REST notify still works)");
        try { DeviceChannelReady?.Invoke(); }
        catch (Exception ex) { _log.LogWarning("DeviceChannelReady: {Message}", ex.Message); }
    }

    private async Task<bool> AuthenticateAsync(ClientWebSocket ws, CancellationToken ct)
    {
        // HA sends auth_required first.
        var hello = await ReceiveMessageAsync(ws, ct);
        if (hello == null) return false;

        await SendAsync(ws, new { type = "auth", access_token = _options.Token }, ct);

        var result = await ReceiveMessageAsync(ws, ct);
        if (result == null) return false;

        using var doc = JsonDocument.Parse(result);
        return doc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "auth_ok";
    }

    private async Task KeepAliveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        Interlocked.Exchange(ref _lastMessage, Environment.TickCount64);
        try
        {
            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                await Task.Delay(PingEvery, ct);
                var silent = TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastMessage));
                if (silent > SilentLimit)
                {
                    _log.LogWarning("No answer from Home Assistant for {Seconds:0} s, connecting again", silent.TotalSeconds);
                    ws.Abort();   // ends the receive loop; the connect loop starts over
                    return;
                }
                // With a limit: a send that is stuck must not keep this from noticing the silence.
                await SendAsync(ws, new { id = Interlocked.Increment(ref _nextId), type = "ping" }, ct).WaitAsync(PingEvery, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is WebSocketException or InvalidOperationException or ObjectDisposedException or TimeoutException)
        {
            ws.Abort();
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            var message = await ReceiveMessageAsync(ws, ct);
            if (message == null) break;
            Interlocked.Exchange(ref _lastMessage, Environment.TickCount64);
            HandleMessage(message);
        }
    }

    private void HandleMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

            switch (type)
            {
                case "result":
                    var cmdId = root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var n) ? n : -1;
                    if (_pending.TryRemove(cmdId, out var waiter))
                    {
                        waiter.TrySetResult(json);
                        break;
                    }
                    var success = !root.TryGetProperty("success", out var okEl) || okEl.ValueKind != JsonValueKind.False;
                    if (!success)
                    {
                        var err = root.TryGetProperty("error", out var errEl) ? errEl.ToString() : "";
                        _log.LogError("command {CmdId} failed: {Err}", cmdId, err);
                        if (cmdId == IdSubMqtt) NoteMqttResult(false);
                        break;
                    }
                    if (cmdId == IdSubMqtt)
                    {
                        NoteMqttResult(true);
                        break;
                    }
                    if (root.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Array)
                        foreach (var entity in res.EnumerateArray())
                            StoreEntity(entity, raiseToast: false);
                    break;

                case "event":
                    if (!root.TryGetProperty("event", out var ev)) break;
                    if (ev.TryGetProperty("event_type", out var etEl) && etEl.GetString() is { } et &&
                        et.EndsWith("_registry_updated", StringComparison.Ordinal))
                    {
                        _ = LoadRegistrySoonAsync(TimeSpan.FromSeconds(3), _cts?.Token ?? CancellationToken.None);
                        break;
                    }
                    if (etEl.ValueKind == JsonValueKind.String && etEl.GetString() is "lovelace_updated" or "panels_updated")
                    {
                        var path = etEl.GetString() == "panels_updated" ? null
                            : ev.TryGetProperty("data", out var saved) ? ReadAttr(saved, "url_path") ?? "" : "";
                        DashboardChanged?.Invoke(path);
                        break;
                    }
                    if (ev.TryGetProperty("topic", out var topicEl) && topicEl.ValueKind == JsonValueKind.String)
                    {
                        var topic = topicEl.GetString() ?? "";
                        var payload = ev.TryGetProperty("payload", out var pEl)
                            ? pEl.ValueKind == JsonValueKind.String ? pEl.GetString() ?? "" : pEl.GetRawText()
                            : "";
                        try { MqttMessage?.Invoke(topic, payload); }
                        catch (Exception ex) { _log.LogWarning("MQTT handler: {Message}", ex.Message); }
                        break;
                    }
                    if (ev.TryGetProperty("notifications", out _))
                    {
                        HandlePersistentNotifications(ev);
                        break;
                    }
                    if (ev.TryGetProperty("data", out var data))
                    {
                        if (data.TryGetProperty("notifications", out _))
                        {
                            HandlePersistentNotifications(data);
                            break;
                        }
                        if (data.TryGetProperty("new_state", out var newState) &&
                            newState.ValueKind == JsonValueKind.Object)
                        {
                            StoreEntity(newState, raiseToast: true);
                            var id = newState.TryGetProperty("entity_id", out var eid) ? eid.GetString() : null;
                            var now = newState.TryGetProperty("state", out var ns) ? ns.GetString() ?? "" : "";
                            string? was = data.TryGetProperty("old_state", out var os) && os.ValueKind == JsonValueKind.Object &&
                                          os.TryGetProperty("state", out var osv) ? osv.GetString() : null;
                            if (!string.IsNullOrEmpty(id) && StateChanged is { } changed)
                            {
                                try { changed(id, was, now); }
                                catch (Exception ex) { _log.LogWarning("state handler: {Message}", ex.Message); }
                            }
                        }
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogError("message parse error: {Message}", ex.Message);
        }
    }

    private void StoreEntity(JsonElement entity, bool raiseToast)
    {
        if (!entity.TryGetProperty("entity_id", out var idEl)) return;
        var id = idEl.GetString();
        if (string.IsNullOrEmpty(id)) return;

        var state = entity.TryGetProperty("state", out var s) ? s.GetString() ?? "" : "";
        string? unit = null;
        string? friendly = null;
        string? icon = null;
        string? deviceClass = null;
        if (entity.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
        {
            if (attrs.TryGetProperty("unit_of_measurement", out var u)) unit = u.GetString();
            if (attrs.TryGetProperty("friendly_name", out var f)) friendly = f.GetString();
            if (attrs.TryGetProperty("icon", out var ic)) icon = ic.GetString();
            // HA only sends "icon" for entities with a CUSTOM icon; default icons are derived from
            // device_class, so capture it to pick a sensible icon when "icon" is absent.
            if (attrs.TryGetProperty("device_class", out var dc)) deviceClass = dc.GetString();
        }

        DateTime? lastChanged = null;
        if (entity.TryGetProperty("last_changed", out var lc) && lc.ValueKind == JsonValueKind.String)
        {
            if (lc.TryGetDateTime(out var lcDt))
                lastChanged = lcDt.ToUniversalTime();
            else if (DateTimeOffset.TryParse(lc.GetString(), CultureInfo.InvariantCulture,
                         DateTimeStyles.AssumeUniversal, out var dto))
                lastChanged = dto.UtcDateTime;
        }

        var stored = new HaState(id, state, unit, friendly, icon, deviceClass, lastChanged, Attributes(entity));
        States.Set(stored);
        EntityStored?.Invoke(stored);

        // Pre-2023.6 HA still exposed persistent_notification.* as states.
        if (raiseToast &&
            id.StartsWith("persistent_notification.", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(state, "off", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(state, "removed", StringComparison.OrdinalIgnoreCase))
        {
            var title = stored.Attribute("title") ?? stored.Attribute("friendly_name") ?? "Home Assistant";
            var msg = stored.Attribute("message") ?? state;
            if (!string.IsNullOrWhiteSpace(msg) && msg is not "notifying" and not "unknown")
                NotificationReceived?.Invoke(title, msg, id);
        }
    }

    private static Dictionary<string, string> Attributes(JsonElement entity)
    {
        var bag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (entity.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
        {
            // Keep every scalar attribute (weather, media, climate, and date-keyed waste schedules
            // such as Stadtreinigung Hamburg: "24.08.2026" → "Gelbe Tonne").
            foreach (var prop in attrs.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                    bag[prop.Name] = prop.Value.GetString() ?? "";
                else if (prop.Value.ValueKind == JsonValueKind.Number)
                    bag[prop.Name] = prop.Value.GetRawText();
                else if (prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    bag[prop.Name] = prop.Value.GetRawText();
                else if (prop.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    bag[prop.Name] = prop.Value.GetRawText();
            }
        }

        return bag;
    }

    /// <summary>
    ///     HA 2023.6+ websocket push from <c>persistent_notification/subscribe</c>.
    ///     <c>current</c> is the snapshot at subscribe time (do not toast). <c>added</c>/<c>updated</c> are live.
    /// </summary>
    private void HandlePersistentNotifications(JsonElement ev)
    {
        var kind = ev.TryGetProperty("type", out var t) ? t.GetString()
            : ev.TryGetProperty("update_type", out var ut) ? ut.GetString()
            : null;
        if (!ev.TryGetProperty("notifications", out var notes)) return;

        _log.LogInformation("persistent_notification event: {Value}", kind ?? "(no type)");

        if (kind is "current" or "removed")
        {
            var n = notes.ValueKind == JsonValueKind.Object ? notes.EnumerateObject().Count()
                : notes.ValueKind == JsonValueKind.Array ? notes.GetArrayLength() : 0;
            if (kind == "current")
                _log.LogInformation("persistent notifications: {N} existing (not toasted)", n);
            return;
        }

        if (kind is not null and not "added" and not "updated") return;

        if (notes.ValueKind == JsonValueKind.Object)
        {
            foreach (var item in notes.EnumerateObject())
                RaiseFromNotification(item.Value, item.Name);
        }
        else if (notes.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in notes.EnumerateArray())
                RaiseFromNotification(item);
        }
    }

    private void RaiseFromNotification(JsonElement n, string? key = null)
    {
        var title = ReadAttr(n, "title") ?? "Home Assistant";
        var msg = ReadAttr(n, "message");
        if (string.IsNullOrWhiteSpace(msg)) return;
        var id = ReadAttr(n, "notification_id") ?? key;
        _log.LogInformation("persistent notification ({Id}): {Title}: {Msg}", id, title, msg);
        NotificationReceived?.Invoke(title, msg, id);
    }

    private static string? ReadAttr(JsonElement n, string name)
    {
        if (!n.TryGetProperty(name, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private async Task SendAsync(ClientWebSocket ws, object payload, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        var bytes = Encoding.UTF8.GetBytes(json);
        await _sendLock.WaitAsync(ct);
        try
        {
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private static async Task<string?> ReceiveMessageAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string BuildWebSocketUrl(string baseUrl)
    {
        var trimmed = (baseUrl ?? "").TrimEnd('/');
        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return "wss://" + trimmed["https://".Length..] + "/api/websocket";
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return "ws://" + trimmed["http://".Length..] + "/api/websocket";
        return "ws://" + trimmed + "/api/websocket"; // assume plain http if no scheme
    }
}
