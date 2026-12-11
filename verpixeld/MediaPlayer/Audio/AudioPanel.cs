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

    /// <summary>
    ///     Width of the wall picture for the RGB565 boards: 160, 240 or 480; 0 picks it from the board (160 for
    ///     the 2.8", 480 for the 3.5"). JPEG boards get the picture in their own size and ignore it.
    /// </summary>
    public int PreviewWidth { get; set; }

    /// <summary>The panel's screen dims with the wall (wall slider, night mode); off: only the panel's own slider.</summary>
    public bool FollowsWall { get; set; }

    public AudioPanel Copy() => (AudioPanel)MemberwiseClone();

    /// <summary>0 stays 0 (automatic); anything else snaps to a width the boards know.</summary>
    public static int NormalizeSetting(int width) => width <= 0 ? 0 : NormalizeWidth(width);

    public static int NormalizeWidth(int width)
    {
        if (width <= 160) return 160;
        if (width <= 240) return 240;
        return 480;
    }
}

/// <summary>
///     A panel with what verpixeld last heard from it, for the settings page. Type: "p4" (10.1" P4 panel),
///     "reterminal" (5" Linux panel), "rp35" / "rp28" (RP2350 boards), "speaker" (no full screen, Phosphor) or
///     "panel" while unknown. PreviewWidth is the setting (0 automatic), Width the one in use.
/// </summary>
public sealed record AudioPanelStatus(
    string Host,
    bool Enabled,
    bool Audio,
    int PreviewWidth,
    bool FollowsWall,
    bool Online,
    string Name,
    string Version,
    bool Primary,
    string Type = "panel",
    int Screen = 2,
    bool Jpeg = false,
    int Width = 480,
    string Link = "",
    int Rssi = 0,
    int Uptime = -1,
    int LatencyMs = 0,
    int WebPort = 5000,
    int? LastSeenSeconds = null);
