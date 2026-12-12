using System.Text.Json;
using verpixeld.Orchestrator;

namespace verpixeld.Tests;

/// <summary>What all walls have in common, and how it comes together from the copies each wall used to have.</summary>
public sealed class SharedSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "shared-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];
    private readonly WallStore _walls;
    private InstallPaths Paths => new(_root);

    public SharedSettingsTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Config"));
        _walls = new WallStore(Paths);
        _walls.Add("Living room", null);
        _walls.Add("Hallway", null);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private string InWall(string id, string path) => Path.Combine(_walls.FolderOf(id), path);
    private void Write(string id, string path, string text) => File.WriteAllText(InWall(id, path), text);
    private SharedStore Run() => SharedMigration.Run(Paths, _walls, _log.Add);

    private static string Share(string id, string name, string path, string? password, bool isDefault = false) => JsonSerializer.Serialize(
        new { Id = id, Name = name, Server = "10.0.0.8", SharePath = path, Username = "u", EncryptedPassword = password, IsDefault = isDefault });

    [Fact]
    public void The_copies_of_the_walls_come_together()
    {
        var living = SharePasswords.OpenOrCreate(InWall("living-room", "Config/.share_key"));
        var hallway = SharePasswords.OpenOrCreate(InWall("hallway", "Config/.share_key"));
        Write("living-room", "Config/appsettings.json", """{ "HomeAssistant": { "Enabled": true, "BaseUrl": "http://10.0.0.4:8123", "Token": "one" } }""");
        Write("hallway", "Config/appsettings.json", """{ "HomeAssistant": { "Enabled": true, "BaseUrl": "http://10.0.0.5:8123", "Token": "other" } }""");
        Write("hallway", "Config/ai.json", """{ "Provider": null, "AzureEndpoint": "https://a", "AzureApiKey": "key", "AzureDeployment": "d", "ScheduleEnabled": true }""");
        Write("living-room", "Config/ai.json", """{ "Provider": "azure", "OpenAiModel": null }""");
        Write("living-room", "Config/network_shares.json", $"[{Share("1", "Films", "films", living.Encrypt("a"), true)}]");
        Write("hallway", "Config/network_shares.json", $"[{Share("2", "Same", "films", hallway.Encrypt("a"), true)},{Share("3", "Music", "music", hallway.Encrypt("b"), true)},{Share("4", "Old", "old", living.Encrypt("c"))}]");
        Write("living-room", "Data/radio_stations.json", """{ "Stations": [ { "Id": "x", "Name": "One", "Url": "http://192.0.2.1/1" }, { "Name": "Bad", "Url": "file:///x" } ] }""");
        Write("hallway", "Data/radio_stations.json", """{ "Stations": [ { "Id": "x", "Name": "Two", "Url": "http://192.0.2.1/2" }, { "Id": "y", "Name": "Again", "Url": "HTTP://192.0.2.1/1" } ] }""");
        var before = Directory.GetFiles(Path.Combine(_root, "Data"), "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllBytes);

        var shared = Run().Current;

        Assert.Equal(new HaAccess(true, "http://10.0.0.4:8123", "one"), shared.HomeAssistant);   // the default wall's
        Assert.Equal(("azure", "key", true), (shared.Ai.Provider, shared.Ai.AzureApiKey, shared.Ai.CanMakePictures));   // the only one set up
        Assert.Equal("dall-e-3", shared.Ai.OpenAiModel);
        Assert.Equal([("Films", "a", true), ("Music", "b", false), ("Old", null, false)], shared.Shares.Select(s => (s.Name, s.Password, s.IsDefault)));
        Assert.Equal(["One", "Two"], shared.Stations.Select(s => s.Name));
        Assert.Equal("x", shared.Stations[0].Id);      // alarms name it
        Assert.NotEqual("x", shared.Stations[1].Id);

        // says what was different, never what it was
        Assert.Contains(_log, l => l.StartsWith("Home Assistant: 'Hallway'", StringComparison.Ordinal));
        Assert.Contains(_log, l => l.Contains("'Old'"));
        Assert.DoesNotContain(_log, l => l.Contains("other") && l.Contains("token", StringComparison.OrdinalIgnoreCase));
        foreach (var (file, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(file));

        // only once: what a wall still has in its folder does not come back
        var store = Run();
        Assert.True(store.RemoveStation("x"));
        Assert.Equal(["Two"], Run().Current.Stations.Select(s => s.Name));
        Assert.Equal("a", Run().Current.Shares[0].Password);
    }

    [Fact]
    public void Files_that_cannot_be_read_do_not_stop_the_start()
    {
        Write("living-room", "Config/network_shares.json", "[{ x");
        Write("living-room", "Data/radio_stations.json", "");
        var shared = Run().Current;
        Assert.Empty(shared.Shares);
        Assert.Empty(shared.Stations);
        Assert.Equal("", shared.HomeAssistant.Token);
        Assert.Contains(_log, l => l.Contains("network_shares.json cannot be read"));
    }

    [Fact]
    public void A_damaged_file_of_the_orchestrator_stops_the_start()
    {
        Run();
        File.WriteAllText(Path.Combine(_root, "Config", "shared.json"), "{ x");
        Assert.Throws<JsonException>(Run);
    }

    [Fact]
    public void Only_a_change_makes_a_new_state()
    {
        var store = Run();
        var share = store.AddShare("A", "s", "p", null, "u", "pw");
        var second = store.AddShare("B", "s", "q", null, null, null);
        Assert.Equal((true, false), (share.IsDefault, second.IsDefault));
        store.UpdateShare(second.Id, s => s with { IsDefault = true });
        Assert.Equal([false, true], store.Current.Shares.Select(s => s.IsDefault));
        Assert.Null(store.UpdateShare("nobody", s => s));

        var before = store.Current;
        store.SetHomeAssistant(before.HomeAssistant with { });
        Assert.False(store.RemoveShare("nobody"));
        Assert.False(store.MoveStation("nobody", 1));
        Assert.Same(before, store.Current);   // so no wall is told anything
    }
}
