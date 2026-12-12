namespace verpixeld.Walls;

/// <summary>
///     The wall this process drives, as told by the process that manages the walls (<see cref="WallStart" />).
///     Until the manager is a program of its own (verpixeld.Orchestrator), the host also runs without such a
///     message; it then drives a wall itself, with its files directly in Config and Data.
/// </summary>
public static class WallScope
{
    private static WallStart? _start;

    /// <summary>Started by the process that manages the walls: listens on this machine only, files in its own folder.</summary>
    public static bool Managed => _start != null;

    public static string Id => _start?.Id ?? "";
    public static string Name => _start?.Name ?? "";
    public static int Port => _start?.Port ?? 0;

    /// <summary>Folder with Config, Data and Media of the whole installation.</summary>
    public static string Root => _start?.Root ?? AppContext.BaseDirectory;

    /// <summary>This wall may drive the machine's own GPIO, HDMI and SPI.</summary>
    public static bool LocalOutputs => _start?.LocalOutputs ?? true;

    private static HaNames HomeAssistant => _start?.HomeAssistant ?? HaNames.Original;

    /// <summary>Has to run before anything asks for a path (<see cref="Configuration.AppPaths" />).</summary>
    public static void Use(WallStart start)
    {
        if (_start != null) throw new InvalidOperationException("The wall of this process is already set.");
        if (!ValidId(start.Id)) throw new ArgumentException($"'{start.Id}' is not a wall id");
        if (start.Port is < 1 or > 65535) throw new ArgumentException($"{start.Port} is not a port");
        if (!Directory.Exists(start.Root)) throw new ArgumentException($"There is no folder {start.Root}");
        ArgumentNullException.ThrowIfNull(start.HomeAssistant);
        _start = start;
    }

    /// <summary>The wall's own id for e.g. "verpixeld_wall_layout".</summary>
    public static string HaId(string id) => HaId(id, HomeAssistant);

    internal static string HaId(string id, HaNames names) => names.Ids + id["verpixeld".Length..];

    /// <summary>MQTT topic of a device, e.g. "verpixeld/walls/hallway/wall".</summary>
    public static string Topic(string device) => Topic(device, HomeAssistant);

    internal static string Topic(string device, HaNames names) => $"{names.Topics}/{device}";

    /// <summary>Device name in Home Assistant.</summary>
    public static string DeviceName(string name) => HomeAssistant.ShowWallName ? $"{name} {Name}" : name;

    internal static bool ValidId(string? id) =>
        id is { Length: > 0 and <= 24 } && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') &&
        id[0] != '-' && id[^1] != '-';
}
