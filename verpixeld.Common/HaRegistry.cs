using System.Text.Json;

namespace verpixeld.Common;

/// <summary>One HA area (room), the floor it is on and the sensors its settings name.</summary>
public sealed record HaArea(string Id, string Name, string? FloorId, string? TemperatureEntity = null, string? HumidityEntity = null);

/// <summary>One HA floor; Level orders them (EG 0, OG 1, ...).</summary>
public sealed record HaFloor(string Id, string Name, int Level);

/// <summary>
///     What the entity registry says about one entity: its area (its own, else its device's), its device, whether
///     it is a config/diagnostic entity, hidden or disabled, and the decimals its number is shown with.
/// </summary>
public sealed record HaEntityInfo(string EntityId, string? AreaId, string? DeviceId, bool Auxiliary, bool Hidden, int? Decimals = null);

/// <summary>A snapshot of HA's area, floor, device and entity registries (immutable; replaced as a whole).</summary>
public sealed class HaRegistry
{
    public static readonly HaRegistry Empty = new(new Dictionary<string, HaArea>(), new Dictionary<string, HaFloor>(),
        new Dictionary<string, HaEntityInfo>(), new Dictionary<string, string>());

    public IReadOnlyDictionary<string, HaArea> Areas { get; }
    public IReadOnlyDictionary<string, HaFloor> Floors { get; }
    public IReadOnlyDictionary<string, HaEntityInfo> Entities { get; }

    /// <summary>Device id to the device's name (the user's name when set).</summary>
    public IReadOnlyDictionary<string, string> DeviceNames { get; }

    private HaRegistry(IReadOnlyDictionary<string, HaArea> areas, IReadOnlyDictionary<string, HaFloor> floors,
        IReadOnlyDictionary<string, HaEntityInfo> entities, IReadOnlyDictionary<string, string> deviceNames)
    {
        Areas = areas;
        Floors = floors;
        Entities = entities;
        DeviceNames = deviceNames;
    }

    public HaEntityInfo? Entity(string entityId) => Entities.TryGetValue(entityId, out var e) ? e : null;

    public HaArea? AreaOf(string entityId) =>
        Entity(entityId)?.AreaId is { } a && Areas.TryGetValue(a, out var area) ? area : null;

    /// <summary>The other entities of the same device.</summary>
    public IEnumerable<HaEntityInfo> Siblings(string entityId) =>
        Entity(entityId)?.DeviceId is { } d ? Entities.Values.Where(e => e.DeviceId == d) : [];

    /// <summary>Builds the snapshot from the four "result" messages (floors may be null on older HA).</summary>
    public static HaRegistry Parse(string areasJson, string? floorsJson, string devicesJson, string entitiesJson)
    {
        var areas = new Dictionary<string, HaArea>(StringComparer.Ordinal);
        foreach (var a in Items(areasJson))
            if (Str(a, "area_id") is { } id)
                areas[id] = new HaArea(id, Str(a, "name") ?? id, Str(a, "floor_id"),
                    Str(a, "temperature_entity_id"), Str(a, "humidity_entity_id"));

        var floors = new Dictionary<string, HaFloor>(StringComparer.Ordinal);
        if (floorsJson != null)
            foreach (var f in Items(floorsJson))
                if (Str(f, "floor_id") is { } id)
                    floors[id] = new HaFloor(id, Str(f, "name") ?? id,
                        f.TryGetProperty("level", out var l) && l.TryGetInt32(out var lv) ? lv : 0);

        var deviceArea = new Dictionary<string, string?>(StringComparer.Ordinal);
        var deviceNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var d in Items(devicesJson))
            if (Str(d, "id") is { } id)
            {
                deviceArea[id] = Str(d, "area_id");
                if ((Str(d, "name_by_user") ?? Str(d, "name")) is { } name) deviceNames[id] = name;
            }

        var entities = new Dictionary<string, HaEntityInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Items(entitiesJson))
        {
            if (Str(e, "entity_id") is not { } id) continue;
            var device = Str(e, "device_id");
            var area = Str(e, "area_id") ?? (device != null && deviceArea.TryGetValue(device, out var da) ? da : null);
            var aux = Str(e, "entity_category") != null;
            var hidden = Str(e, "hidden_by") != null || Str(e, "disabled_by") != null;
            entities[id] = new HaEntityInfo(id, area, device, aux, hidden, Decimals(e));
        }
        return new HaRegistry(areas, floors, entities, deviceNames);
    }

    /// <summary>What the user set, else what the integration suggests.</summary>
    private static int? Decimals(JsonElement entity)
    {
        if (!entity.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in new[] { "display_precision", "suggested_display_precision" })
            if (options.TryGetProperty("sensor", out var of) && of.ValueKind == JsonValueKind.Object &&
                of.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var decimals))
                // What an integration suggests is often more than a wall has use for ("389.930 W"); what the user chose counts.
                return key == "display_precision" || decimals <= 1 ? decimals : null;
        return null;
    }

    private static List<JsonElement> Items(string resultJson)
    {
        using var doc = JsonDocument.Parse(resultJson);
        var root = doc.RootElement;
        if (!root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("result", out var r) || r.ValueKind != JsonValueKind.Array)
            return [];
        return r.EnumerateArray().Select(x => x.Clone()).ToList();
    }

    private static string? Str(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s
            ? s
            : null;
}
