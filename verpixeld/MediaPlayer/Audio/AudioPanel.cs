namespace verpixeld.MediaPlayer.Audio;

/// <summary>
///     One audio panel verpixeld talks to (RP2350 board, reTerminal, later the P4 board). Stored in the
///     "PixTone:Panels" settings list.
/// </summary>
public sealed class AudioPanel
{
    /// <summary>IPv4 address of the panel.</summary>
    public string Host { get; set; } = "";

    /// <summary>
    ///     The name the panel reports ("host" in its /status), remembered so verpixeld can find it again when its
    ///     address changes (the reTerminal moving between LAN and Wi-Fi).
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>The panel gets the play state, lists, title, cover, clock and wall picture, and its keys work.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The panel plays the sound. Several may; they get the same packets on the same schedule.</summary>
    public bool Audio { get; set; }

    /// <summary>Width of the wall picture: 160 (2.8"), 240 or 480 (3.5", reTerminal).</summary>
    public int PreviewWidth { get; set; } = 480;

    /// <summary>The panel's screen dims with the wall (wall slider, night mode); off: only the panel's own slider.</summary>
    public bool FollowsWall { get; set; }

    public AudioPanel Copy() => (AudioPanel)MemberwiseClone();

    public static int NormalizeWidth(int width)
    {
        if (width <= 160) return 160;
        if (width <= 240) return 240;
        return 480;
    }
}

/// <summary>A panel with what verpixeld last heard from it, for the settings page.</summary>
public sealed record AudioPanelStatus(
    string Host,
    bool Enabled,
    bool Audio,
    int PreviewWidth,
    bool FollowsWall,
    bool Online,
    string Name,
    string Version,
    bool Primary);
