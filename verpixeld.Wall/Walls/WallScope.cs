using System.Security.Cryptography;
using System.Text;

namespace verpixeld.Walls;

/// <summary>
///     The wall this process drives, as told by the orchestrator (<see cref="WallStart" />). A wall knows no
///     other wall and does not know whether it is the default one.
/// </summary>
public static class WallScope
{
    private static WallStart? _start;
    private static volatile WallShared _shared = new(null, SharedSettings.Empty);

    private static WallStart Start => _start ?? throw new InvalidOperationException("The wall of this process is not set yet.");

    public static string Id => Start.Id;
    public static string Name => Start.Name;
    public static int Port => Start.Port;

    /// <summary>Folders of the whole installation.</summary>
    public static InstallPaths Install { get; private set; } = null!;

    /// <summary>This wall may drive the machine's own GPIO, HDMI and SPI.</summary>
    public static bool LocalOutputs => Start.LocalOutputs;

    /// <summary>Where panels and people reach this wall from outside, e.g. https://host:5001/wall/hallway.</summary>
    public static string? Address => _shared.Address;

    /// <summary>The panels this wall starts with; later ones come as <see cref="WallProcess.PanelsPath" />.</summary>
    public static WallPanels FirstPanels => Start.Panels;

    /// <summary>The settings all walls have in common. Read them when they are needed, they can change at any time.</summary>
    public static SharedSettings Shared => _shared.Settings;

    /// <summary><see cref="Shared" /> changed. The orchestrator waits until everybody has dealt with it.</summary>
    public static event Action? SharedChanged;

    /// <summary>Has to run before anything asks for a path (<see cref="Configuration.AppPaths" />).</summary>
    public static void Use(WallStart start)
    {
        if (_start != null) throw new InvalidOperationException("The wall of this process is already set.");
        if (!WallProcess.IsValidId(start.Id)) throw new ArgumentException($"'{start.Id}' is not a wall id");
        if (start.Port is < 1 or > 65535) throw new ArgumentException($"{start.Port} is not a port");
        if (!Directory.Exists(start.Root)) throw new ArgumentException($"There is no folder {start.Root}");
        ArgumentNullException.ThrowIfNull(start.HomeAssistant);
        ArgumentNullException.ThrowIfNull(start.Shared);
        ArgumentNullException.ThrowIfNull(start.Panels);
        ArgumentException.ThrowIfNullOrEmpty(start.Secret);
        _shared = start.Shared;
        Install = new InstallPaths(start.Root);
        _start = start;
    }

    public static void Update(WallShared shared)
    {
        _shared = shared;
        SharedChanged?.Invoke();
    }

    public static bool IsSecret(string? word) =>
        word != null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(word), Encoding.UTF8.GetBytes(Start.Secret));

    /// <summary>The wall's own id for e.g. "verpixeld_wall_layout".</summary>
    public static string HaId(string id) => HaId(id, Start.HomeAssistant);

    internal static string HaId(string id, HaNames names) => names.Ids + id["verpixeld".Length..];

    /// <summary>MQTT topic of a device, e.g. "verpixeld/walls/hallway/wall".</summary>
    public static string Topic(string device) => Topic(device, Start.HomeAssistant);

    internal static string Topic(string device, HaNames names) => $"{names.Topics}/{device}";

    /// <summary>Device name in Home Assistant.</summary>
    public static string DeviceName(string name) => Start.HomeAssistant.ShowWallName ? $"{name} {Name}" : name;
}
