namespace verpixeld.Orchestrator;

/// <summary>A wall as the orchestrator knows it.</summary>
/// <param name="HomeAssistant">Fixed when the wall is set up, see <see cref="HaNames" />.</param>
/// <param name="LocalOutputs">It may drive this machine's GPIO, HDMI and SPI. True for one wall at most.</param>
public sealed record Wall(string Id, string Name, HaNames HomeAssistant, bool LocalOutputs = false);

/// <summary>Content of Config/orchestrator.json.</summary>
public sealed class WallList
{
    public int Version { get; set; } = 1;

    /// <summary>Tells this installation from others, whatever its address is. Made once.</summary>
    public string HostId { get; set; } = "";

    /// <summary>Answers requests that name no wall. The wall itself does not know.</summary>
    public string DefaultWall { get; set; } = "";

    /// <summary>The address people open the page under, e.g. https://192.168.1.20:5001.</summary>
    public string? Address { get; set; }

    public List<Wall> Walls { get; set; } = [];
}
