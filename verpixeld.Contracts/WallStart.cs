namespace verpixeld.Contracts;

/// <summary>
///     What a wall process is told when it starts: one line of JSON on standard input. Standard input stays open
///     afterwards; when it closes, the wall ends.
/// </summary>
/// <param name="Id">Folder under Data/Walls and part of its address.</param>
/// <param name="Port">Loopback port the wall listens on.</param>
/// <param name="Root">Folder with Config, Data and Media of the whole installation.</param>
/// <param name="LocalOutputs">The wall may drive this machine's GPIO, HDMI and SPI. True for one wall at most.</param>
/// <param name="Panels">The panels it has from the start, so sound that resumes finds its way.</param>
/// <param name="Secret">Word that opens <c>/internal/…</c> for the orchestrator.</param>
public sealed record WallStart(
    string Id, string Name, int Port, string Root, HaNames HomeAssistant, bool LocalOutputs, string Secret, WallShared Shared,
    WallPanels Panels);

/// <summary>
///     What the orchestrator owns and every wall needs. Always the whole state, so a lost message heals with
///     the next one.
/// </summary>
/// <param name="Address">Where panels and people reach this wall from outside; null until somebody opened the page.</param>
/// <param name="Settings">The same for every wall.</param>
public sealed record WallShared(string? Address, SharedSettings Settings);

/// <summary>What a wall says about itself.</summary>
/// <param name="Output">network, hdmi, spi, gpio or simulation.</param>
/// <param name="Hosts">Addresses of the LED panels it sends to.</param>
/// <param name="Light">How bright it is.</param>
public sealed record WallStatus(int Width, int Height, double Fps, string Output, IReadOnlyList<string> Hosts,
    IReadOnlyList<PanelReport> Panels, WallLight Light);

/// <summary>How bright a wall is, or as a request what to change: null leaves it as it is.</summary>
/// <param name="On">Off keeps the brightness for when it is switched on again.</param>
/// <param name="Brightness">In percent, 1 to 100.</param>
/// <param name="NightMode">Whether its own schedule for day and night runs.</param>
public sealed record WallLight(bool? On, int? Brightness, bool? NightMode);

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
