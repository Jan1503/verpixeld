using System.Text.Json.Nodes;

namespace verpixeld.Configuration;

/// <summary>The settings of this wall (Config/appsettings.json in its folder), see <see cref="SettingsFile" />.</summary>
public static class AppSettingsStore
{
    private static readonly SettingsFile Settings = new(AppPaths.AppSettings);

    public static string ConfigPath => Settings.Path;

    public static void Update(Action<JsonNode> change) => Settings.Update(change);

    public static JsonNode Load() => Settings.Load();

    public static JsonObject Section(JsonNode root, string name) => SettingsFile.Section(root, name);

    public static void Set(JsonObject section, string key, JsonNode? value) => section[key] = value;

    public static T Get<T>(string sectionName) where T : class, new() => Settings.Get<T>(sectionName);
}
