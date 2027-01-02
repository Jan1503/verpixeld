using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using PixTone;

namespace verpixeld.Orchestrator;

/// <summary>
///     Home Assistant for the touch panels: rooms (HA areas, by floor) with the things in them that can be switched,
///     favorites, and two alerts that go to every full panel (<see cref="PanelAlerts" />): the doorbell
///     (any HA event entity of device class doorbell, e.g. DoorBird) with the door's camera and opener, and smoke
///     (any binary sensor of device class smoke, carbon monoxide or gas that is on). The panel never talks to HA
///     itself: no token on the panel, and one connection for all of them.
/// </summary>
[LogTag("HOME")]
public sealed class PanelHomeService
{
    public const string FavoritesArea = "fav";
    public const string NoArea = "none";
    private static readonly TimeSpan RingFor = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan OpenWithin = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan TestFor = TimeSpan.FromSeconds(20);

    /// <summary>What the panel can switch, in the order its tiles show.</summary>
    private static readonly string[] Domains =
        ["light", "switch", "fan", "cover", "climate", "lock", "input_boolean", "scene", "script"];

    private static readonly string[] AlarmClasses = ["smoke", "carbon_monoxide", "gas"];

    private readonly HomeAssistantService _ha;
    private readonly ILogger<PanelHomeService> _log;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, bool> _badPictures = new();
    private readonly string _file;
    private Settings _settings = new();

    // the alert the panels get
    private uint _alertId;
    private byte _kind;
    private string _text = "";
    private string? _ringEntity;
    private DateTime _ringAt = DateTime.MinValue, _ringUntil = DateTime.MinValue, _testUntil = DateTime.MinValue;
    private bool _ringTest;
    private string _smokeTestText = "";

    public PanelHomeService(HomeAssistantService ha, string file, ILogger<PanelHomeService> log)
    {
        _ha = ha;
        _log = log;
        _file = file;
        Rings = new DoorRings(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file)) ?? ".", "door-rings"));
        Rings.Prune();
        Load();
        _ha.StateChanged += OnStateChanged;
        _ = Task.Run(WatchAsync);
    }

    /// <summary>A picture of the door camera for every real ring, the last 30 days.</summary>
    public DoorRings Rings { get; }

    /// <summary>A new alert, or the end of one.</summary>
    public event Action? AlertChanged;

    private sealed class Settings
    {
        public List<string> Favorites { get; set; } = [];

        /// <summary>The entity that opens the door (button or lock); empty: the doorbell's "relay 1" button.</summary>
        public string? DoorOpener { get; set; }

        /// <summary>The door camera; empty: the doorbell device's live camera.</summary>
        public string? DoorCamera { get; set; }

        /// <summary>
        ///     The cameras the door shows, side by side (the doorbell's own is often small; a driveway camera
        ///     sees more). Empty: <see cref="DoorCamera" /> alone.
        /// </summary>
        public List<string> DoorCameras { get; set; } = [];
    }

    // ---- rooms and tiles ------------------------------------------------------------------------

    public sealed record AreaView(string Id, string Name, string Floor);

    public sealed record Tile(string Id, string Name, string Kind, string State, bool On, int Level, bool Available,
        string? Value, bool Favorite, string Icon);

    public sealed record AreaPage(string Id, string Name, string Climate, IReadOnlyList<Tile> Tiles);

    public bool Connected => _ha.Connected;

    /// <summary>The rooms that have something to switch, by floor level then name; "No room" last.</summary>
    public IReadOnlyList<AreaView> Areas()
    {
        var reg = _ha.Registry;
        var used = new HashSet<string>(StringComparer.Ordinal);
        var unassigned = false;
        foreach (var e in Controllable(reg))
        {
            var area = reg.Entity(e.EntityId)?.AreaId;
            if (area != null && reg.Areas.ContainsKey(area)) used.Add(area);
            else unassigned = true;
        }
        var list = reg.Areas.Values.Where(a => used.Contains(a.Id))
            .Select(a =>
            {
                var floor = a.FloorId != null && reg.Floors.TryGetValue(a.FloorId, out var f) ? f : null;
                return (a, floor);
            })
            .OrderBy(x => x.floor?.Level ?? int.MaxValue)
            .ThenBy(x => x.floor?.Name ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new AreaView(x.a.Id, x.a.Name, x.floor?.Name ?? ""))
            .ToList();
        if (unassigned) list.Add(new AreaView(NoArea, "No room", ""));
        return list;
    }

    public AreaPage? Area(string id)
    {
        var reg = _ha.Registry;
        var favs = Favorites();
        List<HaState> items;
        string name;
        if (id == FavoritesArea)
        {
            name = "Favorites";
            items = favs.Select(f => _ha.States.TryGet(f, out var s) ? s : (HaState?)null)
                .Where(s => s != null).Select(s => s!.Value).ToList();
        }
        else
        {
            if (id != NoArea && !reg.Areas.ContainsKey(id)) return null;
            name = id == NoArea ? "No room" : reg.Areas[id].Name;
            items = Controllable(reg)
                .Where(e => id == NoArea
                    ? reg.Entity(e.EntityId)?.AreaId is not { } a || !reg.Areas.ContainsKey(a)
                    : reg.Entity(e.EntityId)?.AreaId == id)
                .OrderBy(e => Array.IndexOf(Domains, DomainOf(e.EntityId)))
                .ThenBy(e => e.FriendlyName ?? e.EntityId, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        var favSet = new HashSet<string>(favs, StringComparer.OrdinalIgnoreCase);
        var tiles = items.Take(80).Select(e => ToTile(e, id == FavoritesArea || id == NoArea ? null : name, favSet))
            .ToList();
        return new AreaPage(id, name, id is FavoritesArea or NoArea ? "" : Climate(reg, id), tiles);
    }

    private IEnumerable<HaState> Controllable(HaRegistry reg) =>
        _ha.States.All().Where(e =>
        {
            if (Array.IndexOf(Domains, DomainOf(e.EntityId)) < 0) return false;
            var info = reg.Entity(e.EntityId);
            return info == null || (!info.Auxiliary && !info.Hidden);
        });

    private Tile ToTile(HaState e, string? areaName, HashSet<string> favs)
    {
        var domain = DomainOf(e.EntityId);
        var state = e.State;
        var available = state is not ("unavailable" or "unknown") || domain is "scene" or "script";
        var on = state is "on" or "open" or "opening" or "unlocked" or "heat" or "cool" or "auto" or "heat_cool" or "dry"
            or "fan_only";
        var level = -1;
        string? value = null;
        switch (domain)
        {
            case "light":
                if (_ha.States.TryNumber(e.EntityId, "brightness", out var b))
                    level = (int)Math.Round(b * 100 / 255);
                else if (on) level = 100;
                break;
            case "cover":
                if (_ha.States.TryNumber(e.EntityId, "current_position", out var p)) level = (int)p;
                break;
            case "fan":
                if (_ha.States.TryNumber(e.EntityId, "percentage", out var pc)) level = (int)pc;
                break;
            case "climate":
                var cur = _ha.States.TryNumber(e.EntityId, "current_temperature", out var c) ? c : double.NaN;
                var set = _ha.States.TryNumber(e.EntityId, "temperature", out var t) ? t : double.NaN;
                value = double.IsNaN(set)
                    ? double.IsNaN(cur) ? null : $"{cur.ToString("0.0", CultureInfo.InvariantCulture)} °C"
                    : $"{(double.IsNaN(cur) ? "–" : cur.ToString("0.0", CultureInfo.InvariantCulture))} → {set.ToString("0.0", CultureInfo.InvariantCulture)} °C";
                break;
            case "lock":
                on = state == "unlocked" || state == "open";
                break;
        }
        var name = ShortName(e.FriendlyName ?? e.EntityId, areaName);
        return new Tile(e.EntityId, name, domain, state, on, level, available, value, favs.Contains(e.EntityId),
            IconOf(domain, e.FriendlyName ?? name));
    }

    /// <summary>"DG - Büro - Deckenleuchte" in the room "Büro" is "Deckenleuchte".</summary>
    public static string ShortName(string name, string? areaName)
    {
        if (string.IsNullOrEmpty(areaName)) return name;
        var i = name.LastIndexOf(areaName, StringComparison.CurrentCultureIgnoreCase);
        if (i >= 0)
        {
            var rest = name[(i + areaName.Length)..].TrimStart(' ', '-', '–', ':', '·', '_');
            return rest.Length >= 2 ? rest : name;
        }
        // "KG - Büro - Deckenleuchte" in the room "Büro - Uwe": leading parts that are a floor code or a word of
        // the room's name go
        var parts = name.Split(" - ");
        var words = areaName.Split([' ', '-', '–'], StringSplitOptions.RemoveEmptyEntries);
        var k = 0;
        while (k < parts.Length - 1 &&
               (IsFloorCode(parts[k].Trim()) ||
                words.Any(w => string.Equals(w, parts[k].Trim(), StringComparison.CurrentCultureIgnoreCase))))
            k++;
        return k > 0 ? string.Join(" - ", parts[k..]) : name;
    }

    private static bool IsFloorCode(string s) => s.Length is >= 2 and <= 3 && s.All(char.IsUpper);

    private static readonly string[] LightWords = ["leuchte", "lampe", "licht", "light", "lamp", "strahler", "spot", "led"];

    /// <summary>The tile's picture: a bulb for lights and for switches that are lights by name.</summary>
    private static string IconOf(string domain, string name) =>
        domain == "light" || (domain == "switch" && LightWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            ? "bulb"
            : domain;

    /// <summary>"21.4 °C · 48 %" from the room's first temperature and humidity sensors.</summary>
    private string Climate(HaRegistry reg, string areaId)
    {
        string? temp = null, hum = null;
        foreach (var e in _ha.States.All())
        {
            if (!e.EntityId.StartsWith("sensor.", StringComparison.Ordinal)) continue;
            if (e.DeviceClass is not ("temperature" or "humidity")) continue;
            var info = reg.Entity(e.EntityId);
            if (info == null || info.AreaId != areaId || info.Hidden) continue;
            if (!double.TryParse(e.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
            if (e.DeviceClass == "temperature") temp ??= $"{v.ToString("0.0", CultureInfo.InvariantCulture)} {e.Unit ?? "°C"}";
            else hum ??= $"{v.ToString("0", CultureInfo.InvariantCulture)} %";
        }
        return string.Join(" · ", new[] { temp, hum }.Where(s => s != null));
    }

    // ---- actions --------------------------------------------------------------------------------

    /// <summary>
    ///     op: toggle, on, off, level (0..100), open, close, stop, temp (°C), run. Null when done, else why not.
    /// </summary>
    public async Task<string?> ActAsync(string entityId, string op, double? value)
    {
        if (!_ha.States.TryGet(entityId, out var e)) return "Unknown entity";
        var domain = DomainOf(entityId);
        if (Array.IndexOf(Domains, domain) < 0) return "Not switchable here";
        (string service, Dictionary<string, object?>? data)? call = (domain, op) switch
        {
            ("scene" or "script", _) => ("turn_on", null),
            ("lock", "toggle") => (e.State == "locked" ? "unlock" : "lock", null),
            ("lock", "on") => ("unlock", null),
            ("lock", "off") => ("lock", null),
            ("cover", "toggle") => ("toggle", null),
            ("cover", "open" or "on") => ("open_cover", null),
            ("cover", "close" or "off") => ("close_cover", null),
            ("cover", "stop") => ("stop_cover", null),
            ("cover", "level") when value != null => ("set_cover_position",
                new Dictionary<string, object?> { ["position"] = (int)Math.Clamp(value.Value, 0, 100) }),
            ("light", "level") when value != null => value <= 0
                ? ("turn_off", null)
                : ("turn_on", new Dictionary<string, object?> { ["brightness_pct"] = (int)Math.Clamp(value.Value, 1, 100) }),
            ("fan", "level") when value != null => ("set_percentage",
                new Dictionary<string, object?> { ["percentage"] = (int)Math.Clamp(value.Value, 0, 100) }),
            ("climate", "temp") when value != null => ("set_temperature",
                new Dictionary<string, object?> { ["temperature"] = Math.Clamp(value.Value, 5, 30) }),
            ("climate", "toggle") => (e.State == "off" ? "turn_on" : "turn_off", null),
            (_, "toggle") => ("toggle", null),
            (_, "on") => ("turn_on", null),
            (_, "off") => ("turn_off", null),
            _ => null
        };
        if (call == null) return "Not possible";
        var ok = await _ha.CallServiceAsync(domain, call.Value.service, entityId, call.Value.data);
        return ok ? null : "Home Assistant did not do it";
    }

    public IReadOnlyList<string> Favorites()
    {
        lock (_gate) return _settings.Favorites.ToList();
    }

    public void SetFavorite(string entityId, bool on)
    {
        lock (_gate)
        {
            _settings.Favorites.RemoveAll(f => string.Equals(f, entityId, StringComparison.OrdinalIgnoreCase));
            if (on) _settings.Favorites.Add(entityId);
            Save();
        }
    }

    // ---- the door -------------------------------------------------------------------------------

    /// <summary>The doorbell event entity: the one that rang, else the first one known.</summary>
    private string? Doorbell()
    {
        lock (_gate)
            if (_ringEntity != null) return _ringEntity;
        return _ha.States.All().FirstOrDefault(e => IsDoorbell(e.EntityId)).EntityId;
    }

    private bool IsDoorbell(string entityId) =>
        entityId.StartsWith("event.", StringComparison.Ordinal) &&
        _ha.States.TryGet(entityId, out var s) &&
        (s.DeviceClass == "doorbell" || (s.DeviceClass == null && entityId.Contains("doorbell", StringComparison.Ordinal)));

    public string? DoorCamera()
    {
        string? cfg;
        lock (_gate) cfg = _settings.DoorCamera;
        if (!string.IsNullOrWhiteSpace(cfg)) return cfg;
        var bell = Doorbell();
        if (bell == null) return null;
        var cams = _ha.Registry.Siblings(bell).Select(x => x.EntityId)
            .Where(x => x.StartsWith("camera.", StringComparison.Ordinal)).ToList();
        return cams.FirstOrDefault(c => c.EndsWith("_live", StringComparison.Ordinal)) ?? cams.FirstOrDefault();
    }

    public string? DoorOpener()
    {
        string? cfg;
        lock (_gate) cfg = _settings.DoorOpener;
        if (!string.IsNullOrWhiteSpace(cfg)) return cfg;
        var bell = Doorbell();
        if (bell == null) return null;
        return _ha.Registry.Siblings(bell).Select(x => x.EntityId)
            .FirstOrDefault(x => x.StartsWith("button.", StringComparison.Ordinal) &&
                                 x.EndsWith("relay_1", StringComparison.Ordinal));
    }

    /// <summary>The door's cameras, in the order they show (at most two).</summary>
    public IReadOnlyList<string> DoorCameras()
    {
        List<string> list;
        lock (_gate) list = _settings.DoorCameras.Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
        if (list.Count == 0 && DoorCamera() is { } one) list.Add(one);
        return list.Take(2).ToList();
    }

    /// <summary>Sets the door's cameras (null leaves them) and the opener (null leaves it, "" automatic).</summary>
    public void Configure(IReadOnlyList<string>? cameras, string? opener)
    {
        lock (_gate)
        {
            if (cameras != null) _settings.DoorCameras = cameras.Where(c => !string.IsNullOrWhiteSpace(c)).Take(2).ToList();
            if (opener != null) _settings.DoorOpener = opener.Trim().Length == 0 ? null : opener.Trim();
            Save();
        }
    }

    /// <summary>When a doorbell last rang (the newest doorbell event entity's time), or null.</summary>
    public DateTimeOffset? LastRing()
    {
        DateTimeOffset? last = null;
        foreach (var e in _ha.States.All())
            if (IsDoorbell(e.EntityId) &&
                DateTimeOffset.TryParse(e.State, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) &&
                (last == null || at > last))
                last = at;
        return last;
    }

    public string CameraName(string entityId) =>
        _ha.States.TryGet(entityId, out var s) && !string.IsNullOrWhiteSpace(s.FriendlyName) ? s.FriendlyName! : entityId;

    /// <summary>A door camera's picture (index into <see cref="DoorCameras" />) at w x h, a baseline JPEG; or null.</summary>
    public async Task<byte[]?> DoorPictureAsync(int index, int w, int h, CancellationToken ct)
    {
        var cams = DoorCameras();
        if (index < 0 || index >= cams.Count) return null;
        var cam = cams[index];
        var raw = await _ha.CameraImageAsync(cam, ct);
        if (raw == null) return null;
        var jpeg = PanelJpeg.Encode(raw, Math.Clamp(w, 64, 1280), Math.Clamp(h, 64, 800), false, enlarge: true);
        // Home Assistant answers 200 with something else while a camera restarts; the panels ask several times a
        // second, so only the change is logged.
        if (jpeg != null)
            _badPictures.TryRemove(cam, out _);
        else if (_badPictures.TryAdd(cam, true))
            _log.LogWarning("Home Assistant sends no picture for {Camera} ({Bytes} bytes that are none)", cam, raw.Length);
        return jpeg;
    }

    /// <summary>Opens the door, but only while a real ring is recent: a stray request cannot open it.</summary>
    public async Task<string?> OpenDoorAsync()
    {
        lock (_gate)
            if (_ringTest || DateTime.UtcNow - _ringAt > OpenWithin) return "Only right after the doorbell rang";
        var opener = DoorOpener();
        if (opener == null) return "No door opener known";
        var domain = DomainOf(opener);
        var ok = domain switch
        {
            "button" => await _ha.CallServiceAsync("button", "press", opener),
            "lock" => await _ha.CallServiceAsync("lock", "open", opener),
            "switch" => await _ha.CallServiceAsync("switch", "turn_on", opener),
            _ => false
        };
        _log.LogInformation("Door opened from a panel ({Opener}): {Ok}", opener, ok);
        return ok ? null : "The door did not open";
    }

    // ---- smoke detectors ------------------------------------------------------------------------

    /// <summary>One detector: where, whether it alarms, its battery, and what else it reports (on, by HA's name).</summary>
    public sealed record Detector(string Id, string Name, string Room, string Kind, bool Alarm, bool Available,
        int Battery, IReadOnlyList<string> Notes);

    public IReadOnlyList<Detector> Detectors()
    {
        var reg = _ha.Registry;
        var list = new List<Detector>();
        foreach (var e in _ha.States.All())
        {
            if (!e.EntityId.StartsWith("binary_sensor.", StringComparison.Ordinal) ||
                Array.IndexOf(AlarmClasses, e.DeviceClass) < 0)
                continue;
            var info = reg.Entity(e.EntityId);
            if (info?.Hidden == true) continue;
            var device = info?.DeviceId is { } d && reg.DeviceNames.TryGetValue(d, out var dn) ? dn : null;
            var battery = -1;
            var notes = new List<string>();
            foreach (var sib in reg.Siblings(e.EntityId))
            {
                if (sib.EntityId == e.EntityId || !_ha.States.TryGet(sib.EntityId, out var s)) continue;
                if (sib.EntityId.StartsWith("sensor.", StringComparison.Ordinal) && s.DeviceClass == "battery" &&
                    double.TryParse(s.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
                    battery = (int)Math.Round(b);
                else if (sib.EntityId.StartsWith("binary_sensor.", StringComparison.Ordinal) && s.State == "on")
                    notes.Add(ShortName(s.FriendlyName ?? sib.EntityId, device));
            }
            list.Add(new Detector(e.EntityId, device ?? ShortName(e.FriendlyName ?? e.EntityId, null),
                reg.AreaOf(e.EntityId)?.Name ?? "", e.DeviceClass ?? "smoke", e.State == "on",
                e.State is not ("unavailable" or "unknown"), battery, notes));
        }
        // alarms first, then by room
        return list.OrderByDescending(x => x.Alarm).ThenBy(x => x.Room.Length == 0)
            .ThenBy(x => x.Room, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ---- alerts ---------------------------------------------------------------------------------

    public sealed record AlertView(uint Id, string Kind, string Text, int Cameras, bool CanOpen);

    public AlertView Alert()
    {
        lock (_gate)
            return new AlertView(_alertId, _kind switch { 1 => "ring", 2 => "smoke", _ => "none" }, _text,
                _kind == 1 ? DoorCameras().Count : 0, _kind == 1 && !_ringTest && DoorOpener() != null);
    }

    /// <summary>Someone answered on a panel: the ring ends on every panel.</summary>
    public void DismissRing()
    {
        lock (_gate)
        {
            if (_kind != 1) return;
            _ringUntil = DateTime.MinValue;
        }
        Update();
    }

    public void Test(string kind)
    {
        lock (_gate)
        {
            if (kind == "smoke")
            {
                _smokeTestText = "Test · smoke alarm";
                _testUntil = DateTime.UtcNow + TestFor;
            }
            else
            {
                _ringTest = true;
                _ringEntity = null;
                _ringAt = DateTime.UtcNow;
                _ringUntil = DateTime.UtcNow + TestFor;
            }
        }
        Update();
    }

    private void OnStateChanged(string entityId, string? was, string now)
    {
        if (entityId.StartsWith("binary_sensor.", StringComparison.Ordinal))
        {
            if (_ha.States.TryGet(entityId, out var s) && Array.IndexOf(AlarmClasses, s.DeviceClass) >= 0)
                Update();
            return;
        }
        if (!IsDoorbell(entityId) || was == null || was == now) return;
        // An event entity's state is the time it last fired. One from long ago is HA coming back, not a ring.
        if (!DateTimeOffset.TryParse(now, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ||
            (DateTimeOffset.UtcNow - at).Duration() > TimeSpan.FromSeconds(30))
            return;
        lock (_gate)
        {
            _ringTest = false;
            _ringEntity = entityId;
            _ringAt = DateTime.UtcNow;
            _ringUntil = DateTime.UtcNow + RingFor;
        }
        _log.LogInformation("Doorbell: {Entity}", entityId);
        Update();
        _ = KeepRingPictureAsync(at);
    }

    /// <summary>Keeps the first door camera's picture of a ring (asked again once when HA sends none).</summary>
    private async Task KeepRingPictureAsync(DateTimeOffset at)
    {
        try
        {
            var cam = DoorCameras().FirstOrDefault();
            if (cam == null) return;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0) await Task.Delay(1500, cts.Token).ConfigureAwait(false);
                var raw = await _ha.CameraImageAsync(cam, cts.Token).ConfigureAwait(false);
                var jpeg = raw == null ? null : PanelJpeg.Encode(raw, 1280, 720, false);
                if (jpeg == null) continue;
                Rings.Save(at, jpeg);
                return;
            }
            _log.LogWarning("No picture of the ring from {Camera}", cam);
        }
        catch (Exception ex)
        {
            _log.LogWarning("Ring picture: {Message}", ex.Message);
        }
    }

    /// <summary>Works out what the panels show: smoke before the doorbell. A new alert gets a new id.</summary>
    private void Update()
    {
        var reg = _ha.Registry;
        var smoking = _ha.States.All()
            .Where(e => e.EntityId.StartsWith("binary_sensor.", StringComparison.Ordinal) && e.State == "on" &&
                        Array.IndexOf(AlarmClasses, e.DeviceClass) >= 0)
            .ToList();
        byte kind;
        string text;
        var changed = false;
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            if (smoking.Count > 0)
            {
                kind = 2;
                var where = smoking.Select(e => reg.AreaOf(e.EntityId)?.Name ?? e.FriendlyName ?? e.EntityId)
                    .Distinct().ToList();
                var what = smoking.Any(e => e.DeviceClass == "smoke") ? "Smoke" :
                    smoking.Any(e => e.DeviceClass == "carbon_monoxide") ? "Carbon monoxide" : "Gas";
                text = $"{what} · {string.Join(", ", where)}";
            }
            else if (now < _testUntil)
            {
                kind = 2;
                text = _smokeTestText;
            }
            else if (now < _ringUntil)
            {
                kind = 1;
                var bell = _ringEntity;
                var area = bell == null ? null : reg.AreaOf(bell)?.Name;
                var device = bell != null && reg.Entity(bell)?.DeviceId is { } d && reg.DeviceNames.TryGetValue(d, out var dn)
                    ? dn
                    : null;
                text = _ringTest ? "Test · doorbell" : area ?? device ?? "Front door";
            }
            else
            {
                kind = 0;
                text = "";
            }
            if (kind != _kind || text != _text || (kind == 1 && _ringAt > _lastRingSent))
            {
                if (kind != 0) _alertId++;
                if (kind == 1) _lastRingSent = _ringAt;
                _kind = kind;
                _text = text;
                changed = true;
            }
        }
        if (!changed) return;
        if (kind == 2) _log.LogWarning("ALARM: {Text}", text);
        AlertChanged?.Invoke();
    }

    private DateTime _lastRingSent = DateTime.MinValue;

    /// <summary>What is the case now, as the panels want to hear it (<c>VALR</c>).</summary>
    internal byte[] AlertPacket()
    {
        var a = Alert();
        byte kind = a.Kind switch { "ring" => 1, "smoke" => 2, _ => 0 };
        // bit 0 a camera, bit 1 the door opens, bits 2-3 how many cameras
        var flags = (byte)((a.Cameras > 0 ? 1 : 0) | (a.CanOpen ? 2 : 0) | (Math.Min(a.Cameras, 3) << 2));
        return PixToneProtocol.AlertPacket(a.Id, kind, flags, a.Text);
    }

    /// <summary>Ends rings and tests on time, and catches smoke after a reconnect (no state_changed then).</summary>
    private async Task WatchAsync()
    {
        while (true)
        {
            await Task.Delay(2000).ConfigureAwait(false);
            try { Update(); }
            catch (Exception ex) { _log.LogWarning("alerts: {Message}", ex.Message); }
        }
    }

    // ---- settings file --------------------------------------------------------------------------

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private void Load()
    {
        try
        {
            if (File.Exists(_file))
                _settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(_file), Json) ?? new Settings();
        }
        catch (Exception ex)
        {
            _log.LogWarning("{File}: {Message}", _file, ex.Message);
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllText(_file, JsonSerializer.Serialize(_settings, Json));
        }
        catch (Exception ex)
        {
            _log.LogWarning("{File}: {Message}", _file, ex.Message);
        }
    }

    public static string DomainOf(string entityId)
    {
        var dot = entityId.IndexOf('.');
        return dot > 0 ? entityId[..dot] : "";
    }
}
