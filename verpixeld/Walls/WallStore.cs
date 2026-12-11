using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using verpixeld.Configuration;

namespace verpixeld.Walls;

/// <summary>An extra wall of this host.</summary>
public sealed record Wall(string Id, string Name);

/// <summary>
///     The list of extra walls (walls.json) and the folder of each one: <c>Config</c> with its settings and
///     <c>Data</c> with its layouts, schedules and so on.
/// </summary>
public sealed class WallStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // A new wall starts with copies of these, so shares, AI keys and radio stations work at once.
    private static readonly string[] CopiedConfig = ["network_shares.json", ".share_key", "ai.json"];
    private static readonly string[] CopiedData = ["radio_stations.json"];

    // Settings a new wall takes over. The others belong to the main wall: its panels, ports and speakers.
    private static readonly string[] CopiedSections = ["ImageCorrection", "HomeAssistant"];

    private readonly string _dir, _mainConfig, _mainData, _file;
    private readonly object _gate = new();
    private Saved _saved;

    public WallStore() : this(AppPaths.WallsDir, AppPaths.ConfigDir, AppPaths.DataDir)
    {
    }

    internal WallStore(string dir, string mainConfig, string mainData)
    {
        (_dir, _mainConfig, _mainData) = (dir, mainConfig, mainData);
        _file = Path.Combine(dir, "walls.json");
        _saved = File.Exists(_file) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file), Json) ?? new Saved() : new Saved();
        _saved.Walls.RemoveAll(w => !WallScope.ValidId(w.Id));
    }

    public IReadOnlyList<Wall> All
    {
        get { lock (_gate) return _saved.Walls.ToList(); }
    }

    public string MainName
    {
        get { lock (_gate) return _saved.MainName; }
    }

    public string FolderOf(string id) => Path.Combine(_dir, id);

    /// <summary>The panel an extra wall was set up with, from its own settings.</summary>
    public IReadOnlyList<string> HostsOf(string id)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(SettingsFile(id)));
            var network = root?["Network"];
            var hosts = (network?["Panels"] as JsonArray ?? []).Select(p => (string?)p?["Host"]).ToList();
            hosts.Add((string?)network?["Host"]);
            return hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>
    ///     Sets up a wall: a folder with settings taken from <paramref name="main" /> (Home Assistant, image
    ///     correction ...), output to <paramref name="panel" />. Without a panel it starts as a simulation. With
    ///     <paramref name="sound" /> the panel also plays the wall's sound (a receiver with a sound card).
    /// </summary>
    public Wall Add(string name, NetworkPanelTarget? panel, IConfiguration main, bool sound = false)
    {
        name = CleanName(name);
        lock (_gate)
        {
            if (string.Equals(name, _saved.MainName, StringComparison.OrdinalIgnoreCase) ||
                _saved.Walls.Any(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"There is already a wall called '{name}'.");

            var wall = new Wall(FreeId(name), name);
            var config = Path.Combine(FolderOf(wall.Id), "Config");
            var data = Path.Combine(FolderOf(wall.Id), "Data");
            Directory.CreateDirectory(config);
            Directory.CreateDirectory(data);
            CopyExisting(CopiedConfig, _mainConfig, config);
            CopyExisting(CopiedData, _mainData, data);
            File.WriteAllText(SettingsFile(wall.Id), InitialSettings(main, panel, sound).ToJsonString(Json));

            _saved.Walls.Add(wall);
            Write();
            return wall;
        }
    }

    public Wall Rename(string id, string name)
    {
        name = CleanName(name);
        lock (_gate)
        {
            var at = _saved.Walls.FindIndex(w => w.Id == id);
            if (at < 0) throw new KeyNotFoundException($"No wall '{id}'.");
            _saved.Walls[at] = _saved.Walls[at] with { Name = name };
            Write();
            return _saved.Walls[at];
        }
    }

    public void RenameMain(string name)
    {
        name = CleanName(name);
        lock (_gate)
        {
            _saved.MainName = name;
            Write();
        }
    }

    /// <summary>Takes the wall off the list. Its folder is kept under <c>_removed</c>.</summary>
    public string Remove(string id)
    {
        lock (_gate)
        {
            if (_saved.Walls.RemoveAll(w => w.Id == id) == 0) throw new KeyNotFoundException($"No wall '{id}'.");
            Write();
            var kept = Path.Combine(_dir, "_removed", $"{id}-{DateTime.Now:yyyyMMdd-HHmmss}");
            if (!Directory.Exists(FolderOf(id))) return kept;
            Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            Directory.Move(FolderOf(id), kept);
            return kept;
        }
    }

    internal static JsonObject InitialSettings(IConfiguration main, NetworkPanelTarget? panel, bool sound = false)
    {
        var root = new JsonObject();
        foreach (var name in CopiedSections)
            if (main.GetSection(name) is var section && section.Exists())
                root[name] = ToNode(section);

        // Two walls must not show every Home Assistant message twice unless someone asks for it.
        if (root["HomeAssistant"] is JsonObject ha)
        {
            if (ha["Toast"] is not JsonObject toast) ha["Toast"] = toast = new JsonObject();
            toast["Enabled"] = false;
        }

        var size = panel == null ? (Width: 256, Height: 128) : (Width: panel.PixelWidth, Height: panel.PixelHeight);
        var mode = panel == null ? "simulation" : "network";
        root["App"] = new JsonObject
        {
            ["DisplayWidth"] = size.Width,
            ["DisplayHeight"] = size.Height,
            ["TargetFps"] = main.GetValue("App:TargetFps", 30),
            ["OutputMode"] = mode,
            ["SimulationMode"] = panel == null,
            ["DefaultFont"] = main["App:DefaultFont"] ?? ""
        };
        var network = new JsonObject
        {
            ["Host"] = panel?.Host ?? "",
            ["Port"] = panel?.Port ?? 7777,
            ["PanelId"] = panel?.PanelId ?? "",
            ["TargetMbps"] = main.GetValue("Network:TargetMbps", 19.0),
            ["ColorBits"] = main.GetValue("Network:ColorBits", 14),
            ["WallWidth"] = size.Width,
            ["WallHeight"] = size.Height
        };
        if (panel != null) network["Panels"] = WebApi.NetworkConfigEndpoints.PanelsNode([panel]);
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

    private static JsonNode? ToNode(IConfigurationSection section)
    {
        var children = section.GetChildren().ToList();
        if (children.Count == 0)
        {
            if (section.Value is not { } v) return null;
            if (bool.TryParse(v, out var b)) return JsonValue.Create(b);
            return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !v.StartsWith('#')
                ? JsonValue.Create(d)
                : JsonValue.Create(v);
        }

        var node = new JsonObject();
        foreach (var child in children) node[child.Key] = ToNode(child);
        return node;
    }

    private string SettingsFile(string id) => Path.Combine(FolderOf(id), "Config", "appsettings.json");

    private static void CopyExisting(IEnumerable<string> names, string from, string to)
    {
        foreach (var name in names)
            if (File.Exists(Path.Combine(from, name)))
                File.Copy(Path.Combine(from, name), Path.Combine(to, name), true);
    }

    private string FreeId(string name)
    {
        var id = IdFrom(name);
        for (var n = 2; _saved.Walls.Any(w => w.Id == id) || Directory.Exists(FolderOf(id)); n++) id = $"{IdFrom(name)}-{n}";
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

    private void Write()
    {
        Directory.CreateDirectory(_dir);
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_saved, Json));
        File.Move(tmp, _file, true);
    }

    private sealed class Saved
    {
        public string MainName { get; set; } = "Main wall";
        public List<Wall> Walls { get; set; } = [];
    }
}
