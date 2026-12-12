using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace verpixeld.Walls;

/// <summary>A wall as the orchestrator knows it.</summary>
public sealed record WallEntry(string Id, string Name, HaNames HomeAssistant, bool LocalOutputs = false);

/// <summary>Content of Config/orchestrator.json.</summary>
public sealed class WallList
{
    public int Version { get; set; } = 1;

    /// <summary>Answers requests that name no wall. The wall itself does not know.</summary>
    public string DefaultWall { get; set; } = "";

    public List<WallEntry> Walls { get; set; } = [];
}

/// <summary>
///     Turns an installation whose host drove a wall itself into one where every wall has its own folder. The
///     host's settings and data are copied to Data/Walls/{id}; nothing old is changed or removed, so the version
///     before can be started again. orchestrator.json is written last: without it the next start begins anew.
/// </summary>
public static class WallMigration
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    // Stay with the installation: shared by all walls, or no business of a wall.
    private static readonly string[] SharedData = ["Walls", "Extensions", "Filters", "Fonts"];
    private static readonly string[] SharedSections = ["WebServer", "Logging"];

    /// <param name="root">Folder with Config and Data.</param>
    /// <param name="appDir">Folder with the shipped appsettings.json.</param>
    /// <param name="environment">Name of the environment, for appsettings.{name}.json.</param>
    /// <param name="variables">Environment variables; those like Network__Host are settings of the first wall.</param>
    public static WallList Run(string root, string appDir, string environment, IDictionary variables, Action<string> log)
    {
        var configDir = Path.Combine(root, "Config");
        var dataDir = Path.Combine(root, "Data");
        var wallsDir = Path.Combine(dataDir, "Walls");
        var file = Path.Combine(configDir, "orchestrator.json");
        if (File.Exists(file))
            return JsonSerializer.Deserialize<WallList>(File.ReadAllText(file), Json) ??
                   throw new InvalidDataException($"{file} is empty");

        var (oldName, others) = ReadOldList(Path.Combine(wallsDir, "walls.json"));
        var name = Free(oldName ?? "Wall 1", n => others.Any(w => string.Equals(w.Name, n, StringComparison.OrdinalIgnoreCase)), " ");
        var id = Free(WallStore.IdFrom(name), i => others.Any(w => w.Id == i), "-");
        log($"first start with equal walls: the wall of this host becomes '{name}' ({id})");

        Directory.CreateDirectory(configDir);
        var folder = Path.Combine(wallsDir, id);
        var building = Path.Combine(wallsDir, "_new");
        if (Directory.Exists(building)) Directory.Delete(building, true);
        if (Directory.Exists(folder))
        {
            // Not on the list, so from an attempt that was cut off. Kept, in case somebody put it there.
            var kept = Path.Combine(wallsDir, "_removed", $"{id}-{DateTime.Now:yyyyMMdd-HHmmss}");
            Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            Directory.Move(folder, kept);
            log($"moved an unlisted folder out of the way: {kept}");
        }

        var settings = EffectiveSettings(configDir, appDir, environment, variables);
        var files = Copy(configDir, Path.Combine(building, "Config"), BelongsToWall) +
                    Copy(dataDir, Path.Combine(building, "Data"), n => !SharedData.Contains(n, StringComparer.OrdinalIgnoreCase));
        CopySeamFile(settings, appDir, Path.Combine(building, "Config"));
        File.WriteAllText(Path.Combine(building, "Config", "appsettings.json"), settings.ToJsonString(Json));
        Directory.Move(building, folder);
        log($"copied {files} file(s) to {folder}; settings: {string.Join(", ", settings.Select(s => s.Key))}");

        var list = new WallList { DefaultWall = id, Walls = [new WallEntry(id, name, HaNames.Original, LocalOutputs: true)] };
        list.Walls.AddRange(others.Select(w => new WallEntry(w.Id, w.Name, HaNames.For(w.Id))));
        FileHelper.AtomicWriteAllText(file, JsonSerializer.Serialize(list, Json));
        log($"{list.Walls.Count} wall(s) in {file}");
        return list;
    }

    private static bool BelongsToWall(string name) =>
        !name.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("orchestrator.", StringComparison.OrdinalIgnoreCase) &&
        !name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase);

    private static (string? Name, List<Wall> Walls) ReadOldList(string file)
    {
        if (!File.Exists(file)) return (null, []);
        var old = JsonSerializer.Deserialize<OldList>(File.ReadAllText(file), Json) ?? new OldList();
        var walls = old.Walls.Where(w => WallScope.ValidId(w.Id)).ToList();
        // "Main wall" was the default, not a name somebody chose.
        return (string.IsNullOrWhiteSpace(old.MainName) || old.MainName == "Main wall" ? null : old.MainName, walls);
    }

    private static string Free(string wanted, Func<string, bool> taken, string separator)
    {
        var value = wanted;
        for (var n = 2; taken(value); n++) value = wanted + separator + n;
        return value;
    }

    /// <summary>
    ///     The settings as the host saw them: shipped file, file of the environment, environment variables, saved
    ///     settings, the later ones winning. A wall reads its own file only, so everything has to be in there.
    /// </summary>
    internal static JsonObject EffectiveSettings(string configDir, string appDir, string environment, IDictionary variables)
    {
        var result = new JsonObject();
        Merge(result, Read(Path.Combine(appDir, "appsettings.json")));
        Merge(result, Read(Path.Combine(appDir, $"appsettings.{environment}.json")));
        var saved = Read(Path.Combine(configDir, "appsettings.json"));
        var sections = result.Concat(saved).Select(s => s.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry variable in variables)
        {
            var path = ((string)variable.Key).Split("__");
            if (path.Length > 1 && sections.Contains(path[0])) Set(result, path, (string?)variable.Value ?? "");
        }
        Merge(result, saved);
        foreach (var name in SharedSections)
            if (KeyIn(result, name) is { } key) result.Remove(key);
        return result;
    }

    private static JsonObject Read(string file) => !File.Exists(file)
        ? []
        : JsonNode.Parse(File.ReadAllText(file), null,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? [];

    // Settings are found regardless of upper and lower case.
    private static string? KeyIn(JsonObject node, string name) =>
        node.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

    private static void Merge(JsonObject into, JsonObject from)
    {
        foreach (var (name, value) in from)
        {
            var key = KeyIn(into, name) ?? name;
            if (value is JsonObject inner && into[key] is JsonObject target) Merge(target, inner);
            else into[key] = value?.DeepClone();
        }
    }

    private static void Set(JsonObject root, string[] path, string text)
    {
        var node = root;
        foreach (var part in path[..^1])
        {
            var key = KeyIn(node, part) ?? part;
            if (node[key] is JsonArray) return;   // a list is saved as a whole, never from variables
            if (node[key] is not JsonObject next) node[key] = next = [];
            node = next;
        }

        var last = KeyIn(node, path[^1]) ?? path[^1];
        node[last] = Typed(text, node[last]?.GetValueKind());
    }

    /// <summary>A variable is always text; in the file a number has to be a number, or the section does not load.</summary>
    private static JsonNode Typed(string text, JsonValueKind? before)
    {
        if (before == JsonValueKind.String) return text;
        if (bool.TryParse(text, out var yes)) return yes;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
               number.ToString(CultureInfo.InvariantCulture) == text
            ? number
            : text;
    }

    /// <summary>The seam correction may still lie next to the program instead of in Config.</summary>
    private static void CopySeamFile(JsonObject settings, string appDir, string to)
    {
        var name = Path.GetFileName(settings["Network"]?["SeamCorrectionFile"]?.ToString());
        if (string.IsNullOrEmpty(name)) name = "seam_correction.json";
        var (from, target) = (Path.Combine(appDir, name), Path.Combine(to, name));
        if (File.Exists(from) && !File.Exists(target)) File.Copy(from, target);
    }

    private static int Copy(string from, string to, Func<string, bool>? wanted = null)
    {
        Directory.CreateDirectory(to);
        if (!Directory.Exists(from)) return 0;
        var count = 0;
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            if (wanted?.Invoke(entry.Name) == false) continue;
            var target = Path.Combine(to, entry.Name);
            if (entry is DirectoryInfo) count += Copy(entry.FullName, target);
            else
            {
                File.Copy(entry.FullName, target);
                count++;
            }
        }
        return count;
    }

    private sealed class OldList
    {
        public string? MainName { get; set; }
        public List<Wall> Walls { get; set; } = [];
    }
}
