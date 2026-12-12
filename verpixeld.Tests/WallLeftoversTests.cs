using System.Text.Json.Nodes;
using verpixeld.Orchestrator;

namespace verpixeld.Tests;

/// <summary>The copies the walls had of what belongs to all of them disappear, what is their own stays.</summary>
public sealed class WallLeftoversTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "leftovers-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];
    private readonly WallStore _walls;
    private InstallPaths Paths => new(_root);

    public WallLeftoversTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Config"));
        _walls = new WallStore(Paths);
        _walls.Add("Hallway", null);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string InWall(string path) => Path.Combine(_walls.FolderOf("hallway"), path);
    private void Write(string path, string text) => File.WriteAllText(InWall(path), text);
    private JsonObject Read(string path) => JsonNode.Parse(File.ReadAllText(InWall(path)))!.AsObject();

    [Fact]
    public void Only_what_the_orchestrator_has_taken_over_is_removed()
    {
        Write("Config/appsettings.json", """
            { "App": { "DisplayWidth": 384 }, "Vap1": { "Host": "10.0.0.9" },
              "HomeAssistant": { "Enabled": true, "BaseUrl": "http://10.0.0.4:8123", "Token": "secret", "ExposeDevice": false, "Toast": { "Enabled": true } },
              "PixTone": { "Volume": 36, "Muted": true, "Host": "10.0.0.9", "HostUrl": "https://10.0.0.3", "Panels": [ { "Host": "10.0.0.9" } ] } }
            """);
        Write("Config/appsettings.json.backup", """{ "HomeAssistant": { "Token": "secret" } }""");
        Write("Config/ai.json", """{ "Provider": "azure", "AzureApiKey": "secret", "OpenAiModel": "x", "ScheduleEnabled": true }""");
        Write("Config/network_shares.json", "[]");
        Write("Config/.share_key", "secret");
        Write("Config/nightmode.json", "{}");
        Write("Data/panel_home.json", "{}");
        Write("Data/radio_stations.json", """{ "Stations": [ { "Url": "http://192.0.2.1/1" } ], "Recent": [], "Plays": { "http://192.0.2.1/1": { "Count": 3 } } }""");

        Assert.False(WallLeftovers.Taken(Paths));
        SharedMigration.Run(Paths, _walls, _log.Add);
        PanelMigration.Run(Paths, _walls, _log.Add);
        Assert.True(WallLeftovers.Taken(Paths));
        WallLeftovers.Remove(Paths, _walls, _log.Add);

        var settings = Read("Config/appsettings.json");
        Assert.Equal(["App", "HomeAssistant", "PixTone"], settings.Select(s => s.Key).Where(k => k != "Network"));
        Assert.Equal(["ExposeDevice", "Toast"], settings["HomeAssistant"]!.AsObject().Select(s => s.Key));
        Assert.Equal(["Volume", "Muted"], settings["PixTone"]!.AsObject().Select(s => s.Key));
        Assert.Equal(["ScheduleEnabled"], Read("Config/ai.json").Select(s => s.Key));
        Assert.Equal(["Recent", "Plays"], Read("Data/radio_stations.json").Select(s => s.Key));
        Assert.True(File.Exists(InWall("Config/nightmode.json")));
        Assert.DoesNotContain(Directory.GetFiles(_walls.FolderOf("hallway"), "*", SearchOption.AllDirectories), f => File.ReadAllText(f).Contains("secret"));
        Assert.False(File.Exists(InWall("Config/network_shares.json")));
        Assert.False(File.Exists(InWall("Data/panel_home.json")));

        // it is all still there for the walls, and the next start finds nothing to do
        Assert.Equal("secret", new SharedStore(Paths).Current.HomeAssistant.Token);
        _log.Clear();
        WallLeftovers.Remove(Paths, _walls, _log.Add);
        Assert.Empty(_log);
    }

    [Fact]
    public void Play_counts_that_are_only_in_the_old_list_stay()
    {
        Write("Data/radio_stations.json", """{ "Stations": [ { "Url": "http://192.0.2.1/1", "PlayCount": 3 } ] }""");
        Write("Config/ai.json", "{ damaged");
        WallLeftovers.Remove(Paths, _walls, _log.Add);
        Assert.NotNull(Read("Data/radio_stations.json")["Stations"]);
        Assert.Contains(_log, l => l.Contains("ai.json stays as it is"));
    }
}
