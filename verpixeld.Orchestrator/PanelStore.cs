using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace verpixeld.Orchestrator;

/// <summary>An audio panel and the walls it belongs to: the one it shows and the one whose sound it plays.</summary>
/// <param name="Name">What the panel calls itself, so it is found again when its address changes.</param>
/// <param name="Wall">Id of the wall it shows and controls.</param>
/// <param name="SoundWall">Id of the wall whose sound it plays, null for none.</param>
/// <param name="Enabled">Off: it belongs to no wall until it is switched on again.</param>
/// <param name="PreviewWidth">Width of the wall picture for RGB565 boards, 0 picks it from the board.</param>
/// <param name="FollowsWall">Its screen dims with the wall.</param>
public sealed record Panel(string Host, string Name, string Wall, string? SoundWall = null, bool Enabled = true,
    int PreviewWidth = 0, bool FollowsWall = false);

public sealed record PanelList(IReadOnlyList<Panel> Panels, PanelPicture Picture)
{
    public static PanelList Empty { get; } = new([], WallPanels.None.Picture);
}

/// <summary>The audio panels of the house (Config/panels.json). No wall has panels of its own, they are lent.</summary>
public sealed class PanelStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _file;
    private readonly Lock _gate = new();
    private volatile PanelList _current;

    public PanelStore(InstallPaths paths)
    {
        _file = FileIn(paths);
        // A damaged file stops the start, as with the list of walls: the next change would overwrite it.
        _current = File.Exists(_file)
            ? JsonSerializer.Deserialize<PanelList>(File.ReadAllText(_file)) ?? throw new InvalidDataException($"{_file} is empty")
            : PanelList.Empty;
    }

    internal static string FileIn(InstallPaths paths) => Path.Combine(paths.Config, "panels.json");

    public PanelList Current => _current;

    /// <summary>By address or by name.</summary>
    public Panel? Find(string hostOrName) =>
        _current.Panels.FirstOrDefault(p => p.Host == hostOrName) ??
        _current.Panels.FirstOrDefault(p => SameName(p.Name, hostOrName));

    /// <summary>A new panel shows the wall; a known one stays as it is, except that it can get the wall's sound.</summary>
    public void Add(string host, string wall, bool sound = false)
    {
        host = CheckHost(host);
        Change(list => list.Any(p => p.Host == host)
            ? sound ? [.. list.Select(p => p.Host == host ? p with { SoundWall = wall, Enabled = true } : p)] : list
            : [.. list, new Panel(host, "", wall, sound ? wall : null)]);
    }

    /// <summary>False when there is no such panel.</summary>
    public bool Update(string host, Func<Panel, Panel> change)
    {
        var found = false;
        Change(list => [.. list.Select(p =>
        {
            if (p.Host != host) return p;
            found = true;
            return change(p);
        })]);
        return found;
    }

    public bool Remove(string host)
    {
        var found = _current.Panels.Any(p => p.Host == host);
        Change(list => [.. list.Where(p => p.Host != host)]);
        return found;
    }

    /// <summary>This panel alone plays the wall's sound, and is first in the list: volume and spectrum come from it.</summary>
    public void PlayOnlyOn(string host, string wall)
    {
        host = CheckHost(host);
        Add(host, wall, true);
        Change(list =>
        [
            .. list.Where(p => p.Host == host),
            .. list.Where(p => p.Host != host).Select(p => p.SoundWall == wall ? p with { SoundWall = null } : p)
        ]);
    }

    /// <summary>No panel plays the wall's sound any more.</summary>
    public void Silence(string wall) =>
        Change(list => [.. list.Select(p => p.SoundWall == wall ? p with { SoundWall = null } : p)]);

    /// <summary>A wall is gone: what showed it shows another one.</summary>
    public void Forget(string wall, string? instead) => Change(list =>
    [
        .. list.Select(p => p with
        {
            Wall = p.Wall == wall ? instead ?? "" : p.Wall,
            SoundWall = p.SoundWall == wall ? null : p.SoundWall
        })
    ]);

    public void SetPicture(Func<PanelPicture, PanelPicture> change)
    {
        lock (_gate) Save(_current with { Picture = change(_current.Picture) });
    }

    internal void Set(PanelList list)
    {
        lock (_gate) Save(list);
    }

    private void Change(Func<IReadOnlyList<Panel>, IReadOnlyList<Panel>> change)
    {
        lock (_gate)
        {
            var next = change(_current.Panels);
            if (!next.SequenceEqual(_current.Panels)) Save(_current with { Panels = next });
        }
    }

    private void Save(PanelList next)
    {
        FileHelper.AtomicWriteAllText(_file, JsonSerializer.Serialize(next, Json));   // first: what could not be saved must not count
        _current = next;
    }

    private static string CheckHost(string? host) =>
        IPAddress.TryParse(host?.Trim(), out var ip) && ip.AddressFamily == AddressFamily.InterNetwork
            ? ip.ToString()
            : throw new ArgumentException("IPv4 address required");

    internal static bool SameName(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
}
