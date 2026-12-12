namespace verpixeld.Contracts;

/// <summary>
///     What a wall process is told when it starts. Standard input stays open afterwards; when it closes, the
///     wall ends.
/// </summary>
/// <param name="Id">Folder under Data/Walls and part of its address.</param>
/// <param name="Port">Loopback port the wall listens on.</param>
/// <param name="Root">Folder with Config, Data and Media of the whole installation.</param>
/// <param name="LocalOutputs">The wall may drive this machine's GPIO, HDMI and SPI. True for one wall at most.</param>
public sealed record WallStart(string Id, string Name, int Port, string Root, HaNames HomeAssistant, bool LocalOutputs);

/// <summary>
///     Names of a wall's devices in Home Assistant. They are stored with the wall and never change, because
///     dashboards and automations use them.
/// </summary>
/// <param name="Ids">Start of every unique id, e.g. "verpixeld_hallway".</param>
/// <param name="Topics">Start of every MQTT topic, e.g. "verpixeld/walls/hallway".</param>
/// <param name="ShowWallName">The device names end with the wall's name.</param>
public sealed record HaNames(string Ids, string Topics, bool ShowWallName)
{
    /// <summary>The names from before there were several walls.</summary>
    public static HaNames Original { get; } = new("verpixeld", "verpixeld", false);

    public static HaNames For(string wallId) =>
        new("verpixeld_" + wallId.Replace('-', '_'), "verpixeld/walls/" + wallId, true);
}
