namespace verpixeld.Hardware;

/// <summary>
///     HDMI, SPI and GPIO need host devices the NAS container does not have. On a Pi they belong to one wall at most.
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
        Configuration.AppPaths.RunningInContainer()
            ? "HDMI, SPI and GPIO need the Pi host. In Docker use Network (UDP panel) or Simulation."
            : "HDMI, SPI and GPIO of this machine belong to another wall. Use Network or Simulation.";
}
