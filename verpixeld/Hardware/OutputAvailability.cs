namespace verpixeld.Hardware;

/// <summary>
///     HDMI, SPI and GPIO need host devices the NAS container does not have. On a Pi they belong to the main wall.
/// </summary>
public static class OutputAvailability
{
    public static readonly string[] HostOnlyModes = ["hdmi", "spi", "gpio"];

    public static bool Allows(string? mode, bool inContainer)
    {
        if (!inContainer) return true;
        var m = (mode ?? "").Trim().ToLowerInvariant();
        return m is not ("hdmi" or "spi" or "gpio");
    }

    public static string ContainerBlockMessage =>
        Walls.WallScope.IsExtra
            ? "HDMI, SPI and GPIO belong to the main wall. Extra walls use Network or Simulation."
            : "HDMI, SPI and GPIO need the Pi host. In Docker use Network (UDP panel) or Simulation.";
}
