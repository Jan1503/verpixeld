using System.Text.Json;

namespace verpixeld.Common;

/// <summary>One source or consumer of the energy dashboard of Home Assistant; power is positive towards the house.</summary>
public sealed record HaEnergyEntry(string? EnergyFrom, string? EnergyTo, string? Rate, bool Inverted, string? RateFrom, string? RateTo, string? Charge, string? Name);

/// <summary>The settings of the energy dashboard ("energy/get_prefs").</summary>
public sealed record HaEnergyPrefs(IReadOnlyList<HaEnergyEntry> Grid, IReadOnlyList<HaEnergyEntry> Solar, IReadOnlyList<HaEnergyEntry> Battery,
    IReadOnlyList<HaEnergyEntry> Devices)
{
    public static readonly HaEnergyPrefs None = new([], [], [], []);

    /// <summary>Every statistic in kWh they name.</summary>
    public IReadOnlyList<string> Statistics => Grid.Concat(Solar).Concat(Battery).Concat(Devices)
        .SelectMany(e => new[] { e.EnergyFrom, e.EnergyTo }).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public bool Same(HaEnergyPrefs other) => Grid.SequenceEqual(other.Grid) && Solar.SequenceEqual(other.Solar) &&
                                             Battery.SequenceEqual(other.Battery) && Devices.SequenceEqual(other.Devices);

    public static HaEnergyPrefs Parse(JsonElement result)
    {
        List<HaEnergyEntry> grid = [], solar = [], battery = [], devices = [];
        foreach (var source in Items(result, "energy_sources"))
            switch (Str(source, "type"))
            {
                // Up to 2025 a grid was a list of meters for each direction.
                case "grid" when source.TryGetProperty("flow_from", out _):
                    var (from, to, power) = (Items(source, "flow_from"), Items(source, "flow_to"), Items(source, "power"));
                    for (var i = 0; i < Math.Max(from.Length, Math.Max(to.Length, power.Length)); i++)
                        grid.Add(Entry(i < power.Length ? power[i] : default, i < from.Length ? Str(from[i], "stat_energy_from") : null,
                            i < to.Length ? Str(to[i], "stat_energy_to") : null));
                    break;
                case "grid": grid.Add(Entry(source, Str(source, "stat_energy_from"), Str(source, "stat_energy_to"))); break;
                case "solar": solar.Add(Entry(source, Str(source, "stat_energy_from"), null)); break;
                case "battery": battery.Add(Entry(source, Str(source, "stat_energy_from"), Str(source, "stat_energy_to"))); break;
            }
        foreach (var device in Items(result, "device_consumption"))
            // What is part of another device would count twice.
            if (Str(device, "included_in_stat") == null) devices.Add(Entry(device, Str(device, "stat_consumption"), null));
        return new HaEnergyPrefs(grid, solar, battery, devices);
    }

    private static HaEnergyEntry Entry(JsonElement e, string? from, string? to)
    {
        var rate = Str(e, "stat_rate");
        var config = rate == null && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("power_config", out var c) ? c : default;
        var inverted = rate == null ? Str(config, "stat_rate_inverted") : null;
        return new HaEnergyEntry(from, to, rate ?? Str(config, "stat_rate") ?? inverted, inverted != null,
            Str(config, "stat_rate_from"), Str(config, "stat_rate_to"), Str(e, "stat_soc"), Str(e, "name"));
    }

    private static JsonElement[] Items(JsonElement of, string key) =>
        of.ValueKind == JsonValueKind.Object && of.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToArray() : [];

    private static string? Str(JsonElement o, string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
}
