namespace verpixeld.Common;

/// <summary>
///     The folders of an installation. Config and Data belong to the orchestrator, Data/Walls/{id} to a wall,
///     the rest is shared.
/// </summary>
public sealed class InstallPaths(string root)
{
    public string Root { get; } = root;
    public string Config { get; } = Path.Combine(root, "Config");
    public string Data { get; } = Path.Combine(root, "Data");
    public string Walls { get; } = Path.Combine(root, "Data", "Walls");
    public string Media { get; } = Path.Combine(root, "Media");

    // Plugins and BDFs live next to the program on the Pi. In Docker they live on the Data volume so
    // extras can be dropped in without extra mounts.
    private string Content => RunningInContainer() ? Data : Root;
    public string Extensions => Path.Combine(Content, "Extensions");
    public string Filters => Path.Combine(Content, "Filters");
    public string Fonts => Path.Combine(Content, "Fonts");

    public string WallFolder(string id) => Path.Combine(Walls, id);

    /// <summary>TrueNAS/Docker set this. The Pi host does not.</summary>
    public static bool RunningInContainer() =>
        string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true",
            StringComparison.OrdinalIgnoreCase)
        || File.Exists("/.dockerenv");
}
