namespace verpixeld.Contracts;

/// <summary>
///     The audio panels lent to a wall, always the whole list. The orchestrator repeats it every two seconds; a
///     wall that has not heard from it for <see cref="Lease" /> stops talking to panels, because they may belong to
///     another wall by then.
/// </summary>
/// <param name="Panels">In the orchestrator's order: the first one with sound is the wall's main audio board.</param>
/// <param name="Picture">How panels show their wall, the same everywhere.</param>
public sealed record WallPanels(IReadOnlyList<WallPanel> Panels, PanelPicture Picture)
{
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(6);

    public static WallPanels None { get; } = new([], new PanelPicture(false, 20, false));
}

/// <param name="Control">
///     The panel shows this wall (play state, lists, title, cover, clock, picture, API address) and its keys work on it.
/// </param>
/// <param name="Sound">The panel plays this wall's sound, whichever wall it shows.</param>
/// <param name="PreviewWidth">Width of the wall picture for RGB565 boards, 0 picks it from the board.</param>
/// <param name="FollowsWall">The screen dims with the wall it shows.</param>
public sealed record WallPanel(string Host, bool Control, bool Sound, int PreviewWidth = 0, bool FollowsWall = false);

/// <param name="On">Send the wall picture at all.</param>
/// <param name="Fill">Crop to the middle instead of black bars.</param>
public sealed record PanelPicture(bool On, int Fps, bool Fill);

/// <summary>
///     What a wall last heard from a panel lent to it. Type: "p4" (10.1" P4 panel), "reterminal" (5" Linux panel),
///     "rp35" / "rp28" (RP2350 boards), "speaker" (no full screen) or "panel" while unknown.
/// </summary>
/// <param name="ReportedHost">The address the board says it has, "" while unknown.</param>
/// <param name="Primary">The wall's main audio board.</param>
/// <param name="Screen">2 a full panel, 1 a small text screen, 0 none.</param>
/// <param name="Width">Width of the wall picture in use.</param>
public sealed record PanelReport(string Host, string ReportedHost, bool Online, string Name, string Version, bool Primary,
    string Type, int Screen, bool Jpeg, int Width, string Link, int Rssi, int Uptime, int LatencyMs, int WebPort,
    int? LastSeenSeconds);
