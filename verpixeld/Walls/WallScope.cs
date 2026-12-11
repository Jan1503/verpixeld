namespace verpixeld.Walls;

/// <summary>
///     Which wall this process drives. The main host leaves everything at its default. An extra wall is a second
///     verpixeld process that <see cref="WallHostService" /> starts with these environment variables; it has its
///     own settings, layouts and schedules and listens on this machine only.
/// </summary>
public static class WallScope
{
    public const string IdVariable = "VERPIXELD_WALL";
    public const string NameVariable = "VERPIXELD_WALL_NAME";
    public const string PortVariable = "VERPIXELD_WALL_PORT";

    /// <summary>The proxy tells an extra wall under which address its page was opened.</summary>
    public const string AddressHeader = "X-Wall-Address";

    /// <summary>Null in the main host.</summary>
    public static string? Id { get; } = ReadId();

    public static bool IsExtra => Id != null;

    public static string Name { get; } = Environment.GetEnvironmentVariable(NameVariable) is { Length: > 0 } n ? n : Id ?? "";

    public static int Port { get; } = int.TryParse(Environment.GetEnvironmentVariable(PortVariable), out var p) ? p : 0;

    /// <summary>"verpixeld_wall" stays as it is for the main wall and becomes "verpixeld_hallway_wall" for an extra one.</summary>
    public static string HaId(string id) => HaId(id, Id);

    internal static string HaId(string id, string? wall) =>
        wall == null ? id : "verpixeld_" + wall.Replace('-', '_') + id["verpixeld".Length..];

    /// <summary>MQTT topic of a device: "verpixeld/wall", or "verpixeld/walls/hallway/wall" for an extra wall.</summary>
    public static string Topic(string device) => Topic(device, Id);

    internal static string Topic(string device, string? wall) =>
        wall == null ? "verpixeld/" + device : $"verpixeld/walls/{wall}/{device}";

    /// <summary>Device name in Home Assistant.</summary>
    public static string DeviceName(string name) => IsExtra ? $"{name} {Name}" : name;

    internal static bool ValidId(string? id) =>
        id is { Length: > 0 and <= 24 } && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') &&
        id[0] != '-' && id[^1] != '-';

    private static string? ReadId()
    {
        var id = Environment.GetEnvironmentVariable(IdVariable);
        if (string.IsNullOrEmpty(id)) return null;
        return ValidId(id) ? id : throw new InvalidOperationException($"{IdVariable}: '{id}' is not a wall id");
    }
}
