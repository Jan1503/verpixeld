using System.Text.Json;
using System.Text.Json.Nodes;

namespace verpixeld.Orchestrator;

/// <summary>
///     Removes from the walls' folders what the orchestrator has taken over: access data, network shares, radio
///     stations, the panel lists, rooms and door. Only what is in shared.json, panels.json and panel_home.json by
///     then, so never at the start that collects them. What a wall keeps for itself stays in the same files.
/// </summary>
public static class WallLeftovers
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly string[] HaAccessKeys = [nameof(HaAccess.Enabled), nameof(HaAccess.BaseUrl), nameof(HaAccess.Token)];
    private static readonly string[] PanelKeysKept = ["Volume", "Muted"];
    private static readonly string[] AiKeys = [.. typeof(AiAccess).GetProperties().Where(p => p.CanWrite).Select(p => p.Name)];

    /// <summary>Whether both collections were there before this start.</summary>
    public static bool Taken(InstallPaths paths) => File.Exists(SharedStore.FileIn(paths)) && File.Exists(PanelStore.FileIn(paths));

    public static void Remove(InstallPaths paths, WallStore walls, Action<string> log)
    {
        foreach (var wall in walls.All)
        {
            var folder = walls.FolderOf(wall.Id);
            List<string> removed = [];
            string[] files = ["Config/network_shares.json", "Config/.share_key"];
            if (File.Exists(PanelMigration.HomeFile(paths))) files = [.. files, "Data/panel_home.json"];
            foreach (var file in files) Try(file, () => Delete(file));

            Change("Config/appsettings.json", root =>
            {
                var changed = root.Remove("Vap1");
                if (root["HomeAssistant"] is JsonObject ha) changed |= Without(ha, HaAccessKeys.Contains);
                if (root["PixTone"] is JsonObject sound) changed |= Without(sound, key => !PanelKeysKept.Contains(key));
                return changed;
            });
            Change("Config/ai.json", root => Without(root, key => AiKeys.Contains(key, StringComparer.OrdinalIgnoreCase)));
            // Until the wall has saved its play counts they are only in the old list.
            Change("Data/radio_stations.json", root => root["Plays"] != null && root.Remove("Stations"));

            if (removed.Count == 0) continue;
            WallFolderRights.Apply(paths, folder);
            log($"'{wall.Name}': removed the old copies in {string.Join(", ", removed)}");

            void Change(string file, Func<JsonObject, bool> change) => Try(file, () =>
            {
                var path = Path.Combine(folder, file);
                if (!File.Exists(path)) return;
                if (JsonNode.Parse(File.ReadAllText(path), null, new JsonDocumentOptions
                        { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is not JsonObject root) return;
                if (!change(root)) return;
                FileHelper.AtomicWriteAllText(path, root.ToJsonString(Json));
                removed.Add(file);
                Delete(file + ".backup");   // the version before, with the same tokens
            });

            void Delete(string file)
            {
                var path = Path.Combine(folder, file);
                if (!File.Exists(path)) return;
                File.Delete(path);
                removed.Add(file);
            }

            void Try(string file, Action action)
            {
                try { action(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
                {
                    log($"'{wall.Name}': {file} stays as it is, {e.Message}");
                }
            }
        }
    }

    private static bool Without(JsonObject section, Func<string, bool> gone)
    {
        var keys = section.Select(p => p.Key).Where(gone).ToList();
        foreach (var key in keys) section.Remove(key);
        return keys.Count > 0;
    }
}
