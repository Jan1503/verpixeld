using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PixPlane;

namespace verpixeld.Orchestrator;

/// <summary>
///     The list of walls (Config/orchestrator.json) and the folder of each one under Data/Walls: <c>Config</c>
///     with its settings and <c>Data</c> with its layouts, schedules and so on.
/// </summary>
public sealed class WallStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // A new wall starts with copies of these, so shares, AI keys and radio stations work at once.
    private static readonly string[] CopiedConfig = ["network_shares.json", ".share_key", "ai.json"];
    private static readonly string[] CopiedData = ["radio_stations.json"];

    // Settings a new wall takes over from the default one. The others belong to that wall: its panels and speakers.
    private static readonly string[] CopiedSections = ["ImageCorrection", "HomeAssistant"];

    private readonly InstallPaths _paths;
    private readonly string _file;
    private readonly Lock _gate = new();
    private readonly WallList _list;

    public WallStore(InstallPaths paths)
    {
        _paths = paths;
        _file = FileIn(paths);
        _list = File.Exists(_file) ? Read(_file) : new WallList();
    }

    internal static string FileIn(InstallPaths paths) => Path.Combine(paths.Config, "orchestrator.json");

    /// <summary>A damaged list stops the start: guessing would set up the walls anew and hide the old ones.</summary>
    internal static WallList Read(string file)
    {
        var list = JsonSerializer.Deserialize<WallList>(File.ReadAllText(file), Json) ??
                   throw new InvalidDataException($"{file} is empty");
        if (list.Walls.Find(w => !WallProcess.IsValidId(w.Id)) is { } bad)
            throw new InvalidDataException($"{file}: '{bad.Id}' is not a wall id");
        return list;
    }

    internal static void Write(string file, WallList list) =>
        FileHelper.AtomicWriteAllText(file, JsonSerializer.Serialize(list, Json));

    public IReadOnlyList<Wall> All
    {
        get { lock (_gate) return _list.Walls.ToList(); }
    }

    public Wall? Find(string id)
    {
        lock (_gate) return _list.Walls.Find(w => w.Id == id);
    }

    /// <summary>The wall that answers requests without a wall in their address.</summary>
    public Wall? Default
    {
        get { lock (_gate) return _list.Walls.Find(w => w.Id == _list.DefaultWall) ?? _list.Walls.FirstOrDefault(); }
    }

    /// <summary>The address people open the page under.</summary>
    public string? Address
    {
        get { lock (_gate) return _list.Address; }
    }

    public void SetAddress(string address) => Change(() => _list.Address = address);

    public void SetDefault(string id) => Change(() => _list.DefaultWall = _list.Walls[IndexOf(id)].Id);

    public string FolderOf(string id) => _paths.WallFolder(id);

    /// <summary>
    ///     Sets up a wall: a folder with some settings taken from the default wall, output to
    ///     <paramref name="panel" />. Without a panel it starts as a simulation. With <paramref name="sound" /> the
    ///     panel also plays the wall's sound (a receiver with a sound card).
    /// </summary>
    public Wall Add(string name, PanelAnnouncement? panel, bool sound = false)
    {
        name = CleanName(name);
        lock (_gate)
        {
            RefuseTaken(name, null);
            var like = Default is { } wall ? FolderOf(wall.Id) : null;
            var id = FreeId(name);
            var config = Path.Combine(FolderOf(id), "Config");
            var data = Path.Combine(FolderOf(id), "Data");
            Directory.CreateDirectory(config);
            Directory.CreateDirectory(data);
            JsonObject template = [];
            if (like != null)
            {
                CopyExisting(CopiedConfig, Path.Combine(like, "Config"), config);
                CopyExisting(CopiedData, Path.Combine(like, "Data"), data);
                template = new SettingsFile(Path.Combine(like, "Config", "appsettings.json")).Load() as JsonObject ?? [];
            }
            File.WriteAllText(Path.Combine(config, "appsettings.json"), InitialSettings(template, panel, sound).ToJsonString(Json));
            WallFolderRights.Apply(_paths, FolderOf(id));

            var added = new Wall(id, name, HaNames.For(id), LocalOutputs: _list.Walls.TrueForAll(w => !w.LocalOutputs));
            Change(() => _list.Walls.Add(added));
            return added;
        }
    }

    public Wall Rename(string id, string name)
    {
        name = CleanName(name);
        lock (_gate)
        {
            RefuseTaken(name, id);
            Change(() =>
            {
                var at = IndexOf(id);
                _list.Walls[at] = _list.Walls[at] with { Name = name };
            });
            return _list.Walls[IndexOf(id)];
        }
    }

    /// <summary>Takes the wall off the list. Its folder is kept under <c>_removed</c>.</summary>
    public string Remove(string id)
    {
        lock (_gate)
        {
            Change(() =>
            {
                _list.Walls.RemoveAt(IndexOf(id));
                if (_list.DefaultWall == id) _list.DefaultWall = _list.Walls.FirstOrDefault()?.Id ?? "";
            });
            var kept = Path.Combine(_paths.Walls, "_removed", $"{id}-{DateTime.Now:yyyyMMdd-HHmmss}");
            while (Directory.Exists(kept)) kept += "-2";
            if (!Directory.Exists(FolderOf(id))) return kept;
            Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            Directory.Move(FolderOf(id), kept);
            return kept;
        }
    }

    internal static JsonObject InitialSettings(JsonObject template, PanelAnnouncement? panel, bool sound = false)
    {
        var root = new JsonObject();
        foreach (var name in CopiedSections)
            if (template[name] is JsonObject section)
                root[name] = section.DeepClone();

        // Two walls must not show every Home Assistant message twice unless someone asks for it.
        if (root["HomeAssistant"] is JsonObject ha) SettingsFile.Section(ha, "Toast")["Enabled"] = false;

        var (width, height) = panel is { Width: > 0, Height: > 0 } ? (panel.Width, panel.Height) : (256, 128);
        var app = template["App"] as JsonObject;
        root["App"] = new JsonObject
        {
            ["DisplayWidth"] = width,
            ["DisplayHeight"] = height,
            ["TargetFps"] = app?["TargetFps"]?.DeepClone() ?? 30,
            ["OutputMode"] = panel == null ? "simulation" : "network",
            ["SimulationMode"] = panel == null,
            ["DefaultFont"] = app?["DefaultFont"]?.DeepClone() ?? ""
        };
        var net = template["Network"] as JsonObject;
        var network = new JsonObject
        {
            ["Host"] = panel?.Host ?? "",
            ["Port"] = panel?.UdpPort ?? 7777,
            ["PanelId"] = panel?.Id ?? "",
            ["TargetMbps"] = net?["TargetMbps"]?.DeepClone() ?? 19.0,
            ["ColorBits"] = net?["ColorBits"]?.DeepClone() ?? 14,
            ["WallWidth"] = width,
            ["WallHeight"] = height
        };
        if (panel != null)
            network["Panels"] = new JsonArray(new JsonObject
            {
                ["Host"] = panel.Host, ["Port"] = panel.UdpPort, ["PanelId"] = panel.Id, ["Enabled"] = true,
                ["X"] = 0, ["Y"] = 0, ["Width"] = width, ["Height"] = height, ["Rgb"] = panel.Rgb
            });
        root["Network"] = network;
        root["PixTone"] = sound && panel != null
            ? new JsonObject
            {
                ["Host"] = panel.Host,
                ["Selected"] = true,
                ["Panels"] = new JsonArray(new JsonObject { ["Host"] = panel.Host, ["Enabled"] = true, ["Audio"] = true })
            }
            : new JsonObject { ["Selected"] = false };
        return root;
    }

    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            Write(_file, _list);
        }
    }

    private int IndexOf(string id) =>
        _list.Walls.FindIndex(w => w.Id == id) is >= 0 and var at ? at : throw new KeyNotFoundException($"No wall '{id}'.");

    private void RefuseTaken(string name, string? self)
    {
        if (_list.Walls.Exists(w => w.Id != self && string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"There is already a wall called '{name}'.");
    }

    private static void CopyExisting(IEnumerable<string> names, string from, string to)
    {
        foreach (var name in names)
            if (File.Exists(Path.Combine(from, name)))
                File.Copy(Path.Combine(from, name), Path.Combine(to, name), true);
    }

    private string FreeId(string name)
    {
        var id = IdFrom(name);
        for (var n = 2; _list.Walls.Exists(w => w.Id == id) || Directory.Exists(FolderOf(id)); n++) id = $"{IdFrom(name)}-{n}";
        return id;
    }

    internal static string IdFrom(string name)
    {
        var plain = name.ToLowerInvariant().Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue").Replace("ß", "ss")
            .Normalize(NormalizationForm.FormD);
        var id = new StringBuilder();
        foreach (var c in plain)
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9') id.Append(c);
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && id.Length > 0 && id[^1] != '-') id.Append('-');
            if (id.Length == 20) break;
        }

        var s = id.ToString().Trim('-');
        return s.Length > 0 ? s : "wall";
    }

    private static string CleanName(string? name)
    {
        name = name?.Trim() ?? "";
        if (name.Length is 0 or > 40 || name.Any(char.IsControl)) throw new ArgumentException("The name needs 1 to 40 characters.");
        return name;
    }
}
