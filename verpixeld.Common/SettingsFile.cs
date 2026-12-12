using System.Text.Json;
using System.Text.Json.Nodes;

namespace verpixeld.Common;

/// <summary>
///     A settings file that is changed section by section, so saving one group (e.g. HDMI) cannot wipe Network
///     or HomeAssistant the way a full rewrite would. The previous version is kept as .backup.
/// </summary>
public sealed class SettingsFile(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    // One writer at a time: the web UI and the audio board's volume feedback save from different threads.
    private readonly Lock _gate = new();

    public string Path { get; } = path;

    /// <summary>Load, change and save as one step, so concurrent changes to other sections are kept.</summary>
    public void Update(Action<JsonNode> change)
    {
        lock (_gate)
        {
            var root = Load();
            change(root);
            Save(root);
        }
    }

    public JsonNode Load()
    {
        lock (_gate)
        {
            if (!File.Exists(Path)) return new JsonObject();
            return JsonNode.Parse(File.ReadAllText(Path), null,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }) ?? new JsonObject();
        }
    }

    public void Save(JsonNode node)
    {
        lock (_gate)
        {
            if (System.IO.Path.GetDirectoryName(Path) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            if (File.Exists(Path)) File.Copy(Path, Path + ".backup", true);
            File.WriteAllText(Path, node.ToJsonString(Json));
        }
        Console.WriteLine($"[CONFIG] saved {Path}");
    }

    public T Get<T>(string section) where T : class, new()
    {
        try
        {
            return Load()[section]?.Deserialize<T>(Json) ?? new T();
        }
        catch
        {
            return new T();
        }
    }

    public static JsonObject Section(JsonNode root, string name)
    {
        if (root[name] is JsonObject existing) return existing;
        var created = new JsonObject();
        root[name] = created;
        return created;
    }
}
