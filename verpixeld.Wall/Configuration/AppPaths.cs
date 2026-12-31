using verpixeld.Walls;

namespace verpixeld.Configuration;

/// <summary>
///     Centralised path definitions for all persistent data, configuration, and media of this wall.
///     Every service should use these paths instead of building its own.
///
///     {Root}/Data/Walls/{id}/Config/   settings of this wall
///     {Root}/Data/Walls/{id}/Data/     its layouts, schedules, gallery and state
///     {Root}/Media, Extensions, Filters, Fonts   shared by all walls (<see cref="InstallPaths" />)
/// </summary>
public static class AppPaths
{
    private static readonly string Home = WallScope.Install.WallFolder(WallScope.Id);

    // ── Root directories ──
    public static readonly string ConfigDir = Path.Combine(Home, "Config");
    public static readonly string DataDir = Path.Combine(Home, "Data");
    public static readonly string MediaDir = WallScope.Install.Media;

    // ── Config files ──
    public static readonly string VoiceConfig = Path.Combine(ConfigDir, "voice.json");
    public static readonly string AiConfig = Path.Combine(ConfigDir, "ai.json");
    public static readonly string AlertConfig = Path.Combine(ConfigDir, "alert.json");
    public static readonly string LocalCamConfig = Path.Combine(ConfigDir, "localcam.json");
    public static readonly string NightModeConfig = Path.Combine(ConfigDir, "nightmode.json");
    public static readonly string AppSettings = Path.Combine(ConfigDir, "appsettings.json");

    // ── Data files ──
    public static readonly string Favorites = Path.Combine(DataDir, "favorites.json");
    public static readonly string Playlist = Path.Combine(DataDir, "playlist.json");
    public static readonly string CanvasRotations = Path.Combine(DataDir, "canvas_rotations.json");
    public static readonly string PlayHistory = Path.Combine(DataDir, "play_history.json");
    public static readonly string RadioStations = Path.Combine(DataDir, "radio_stations.json");
    public static readonly string AiHistory = Path.Combine(DataDir, "ai_history.json");
    public static readonly string Drawings = Path.Combine(DataDir, "drawings.json");
    public static readonly string KeywordModel = Path.Combine(DataDir, "keyword_model.table");

    // ── Data directories ──
    public static readonly string GalleryDir = Path.Combine(DataDir, "Gallery");
    public static readonly string AiHistoryDir = Path.Combine(DataDir, "AiHistory");
    public static readonly string LayoutsDir = Path.Combine(DataDir, "Layouts");
    public static readonly string SchedulesDir = Path.Combine(DataDir, "Schedules");

    /// <summary>What extensions keep themselves, such as an ant colony. Made when the first one saves something.</summary>
    public static readonly string ExtensionDataDir = Path.Combine(DataDir, "Extensions");

    public static string ExtensionsDir => WallScope.Install.Extensions;
    public static string FiltersDir => WallScope.Install.Filters;
    public static string FontsDir => WallScope.Install.Fonts;

    // ── Media directories ──
    public static readonly string VideosDir = Path.Combine(MediaDir, "Videos");
    public static readonly string MusicDir = Path.Combine(MediaDir, "Music");
    public static readonly string AudioDir = Path.Combine(MediaDir, "Audio");

    /// <summary>The wall's own folders. The shared ones are the orchestrator's business.</summary>
    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(GalleryDir);
        Directory.CreateDirectory(AiHistoryDir);
        Directory.CreateDirectory(LayoutsDir);
        Directory.CreateDirectory(SchedulesDir);
    }

    public static bool RunningInContainer() => InstallPaths.RunningInContainer();

    /// <summary>
    ///     True where only network panels can be driven: in a container, and for a wall that was not given the
    ///     pins, HDMI and SPI of this machine.
    /// </summary>
    public static bool NetworkOnly => RunningInContainer() || !WallScope.LocalOutputs;

    /// <summary>An absolute path as it is, anything else as a file in the wall's Config folder.</summary>
    public static string ResolveWritableConfigFile(string? relativeOrAbsolute, string fallbackFileName)
    {
        if (!string.IsNullOrWhiteSpace(relativeOrAbsolute) && Path.IsPathRooted(relativeOrAbsolute))
            return relativeOrAbsolute;
        return Path.Combine(ConfigDir, Path.GetFileName(string.IsNullOrWhiteSpace(relativeOrAbsolute)
            ? fallbackFileName
            : relativeOrAbsolute));
    }
}
