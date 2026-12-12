using System.Net;

namespace verpixeld.Orchestrator;

/// <summary>
///     Until there was panels.json every wall had a panel list of its own (PixTone:Panels). The first start without
///     that file collects them, the default wall's first: a panel shows the first wall that had it switched on and
///     plays the sound of the first wall it did that for. Rooms and door (panel_home.json) come along. The walls'
///     copies go at the next start (<see cref="WallLeftovers" />).
/// </summary>
public static class PanelMigration
{
    public static PanelStore Run(InstallPaths paths, WallStore walls, Action<string> log)
    {
        var ordered = walls.All.OrderByDescending(w => w.Id == walls.Default?.Id).ToList();
        var home = HomeFile(paths);
        if (!File.Exists(home) &&
            ordered.Select(w => Path.Combine(walls.FolderOf(w.Id), "Data", "panel_home.json")).FirstOrDefault(File.Exists) is { } old)
            File.Copy(old, home);

        var first = !File.Exists(PanelStore.FileIn(paths));
        var store = new PanelStore(paths);
        if (!first) return store;

        List<Panel> panels = [];
        PanelPicture? picture = null;
        foreach (var wall in ordered)
        {
            var settings = SharedMigration.Read<Settings>(wall.Name, Path.Combine(walls.FolderOf(wall.Id), "Config", "appsettings.json"), log);
            if (settings == null) continue;
            var had = settings.PixTone is { } p && (p.Panels is { Count: > 0 } || p.Host is { Length: > 0 }) ? p : settings.Vap1 ?? settings.PixTone;
            if (had == null) continue;
            var list = PanelsFrom(had);
            foreach (var old1 in list)
            {
                var at = panels.FindIndex(x => x.Host == old1.Host);
                var sound = old1.Audio ? wall.Id : null;
                if (at < 0)
                    panels.Add(new Panel(old1.Host, old1.Name ?? "", wall.Id, sound, old1.Enabled, old1.PreviewWidth, old1.FollowsWall));
                else if (old1.Enabled)
                    panels[at] = panels[at] with
                    {
                        Wall = panels[at].Enabled ? panels[at].Wall : wall.Id,
                        SoundWall = panels[at].SoundWall ?? sound,
                        Enabled = true
                    };
            }
            if (picture == null && list.Count > 0)
                picture = new PanelPicture(had.WallPreview, had.PreviewFps is 0 or 8 or 10 ? 20 : Math.Clamp(had.PreviewFps, 1, 30), had.PreviewFill);
        }

        store.Set(new PanelList(panels, picture ?? new PanelPicture(true, 20, false)));
        log($"{panels.Count} panel(s) in {PanelStore.FileIn(paths)}: " +
            string.Join(", ", panels.Select(p => $"{(p.Name.Length > 0 ? p.Name : p.Host)} shows '{p.Wall}'{(p.SoundWall == null ? "" : $", sound of '{p.SoundWall}'")}")));
        return store;
    }

    internal static string HomeFile(InstallPaths paths) => Path.Combine(paths.Config, "panel_home.json");

    /// <summary>
    ///     The stored panels. Settings from before the list held one board (Host, Selected, PreviewWidth,
    ///     PanelFollowsWall); that board becomes the first panel, nothing is lost.
    /// </summary>
    internal static List<OldPanel> PanelsFrom(OldPixTone o)
    {
        List<OldPanel> raw = o.Panels is { Count: > 0 }
            ? o.Panels
            : [new OldPanel { Host = o.Host ?? "", Enabled = o.Selected, Audio = o.Selected, PreviewWidth = o.PreviewWidth, FollowsWall = o.PanelFollowsWall }];
        return
        [
            .. raw.Where(p => IPAddress.TryParse(p.Host?.Trim(), out _)).Select(p => p with
            {
                Host = p.Host.Trim(),
                Audio = p.Audio && p.Enabled,
                PreviewWidth = PanelWidths.NormalizeSetting(p.PreviewWidth)
            }).DistinctBy(p => p.Host)
        ];
    }

    private sealed record Settings(OldPixTone? PixTone, OldPixTone? Vap1);

    internal sealed record OldPixTone
    {
        public List<OldPanel>? Panels { get; init; }
        public string? Host { get; init; }
        public bool Selected { get; init; }
        public bool WallPreview { get; init; }
        public int PreviewFps { get; init; } = 20;
        public int PreviewWidth { get; init; }
        public bool PreviewFill { get; init; }
        public bool PanelFollowsWall { get; init; }
    }

    internal sealed record OldPanel
    {
        public string Host { get; init; } = "";
        public string? Name { get; init; }
        public bool Enabled { get; init; } = true;
        public bool Audio { get; init; }
        public int PreviewWidth { get; init; }
        public bool FollowsWall { get; init; }
    }
}
