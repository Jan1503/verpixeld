using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using verpixeld.Configuration;
using verpixeld.MediaPlayer.Audio;
using verpixeld.Orchestrator;

namespace verpixeld.Tests;

public sealed class WallMigrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "migration-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];
    private string Root => Path.Combine(_dir, "root");
    private string App => Path.Combine(_dir, "app");

    public WallMigrationTests()
    {
        Directory.CreateDirectory(App);
        Write("app/appsettings.json", """
            { // shipped
              "App": { "DisplayWidth": 256, "DisplayHeight": 128, "OutputMode": "simulation" },
              "Network": { "Host": "", "Port": 7777, "PanelId": "", "ColorBits": 14 },
              "WebServer": { "HttpPort": 5000 }, "Logging": {} }
            """);
        Write("app/appsettings.Docker.json", """{ "App": { "OutputMode": "network" }, "Network": { "TargetMbps": 60 } }""");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private void Write(string path, string text)
    {
        var file = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private WallList Run(params (string, string)[] variables)
    {
        var all = new Hashtable();
        foreach (var (name, value) in variables) all[name] = value;
        return WallMigration.Run(new InstallPaths(Root), App, "Docker", all, _log.Add);
    }

    private string InWall(string id, string path) => Path.Combine(Root, "Data", "Walls", id, path);
    private JsonNode Settings(string id) => JsonNode.Parse(File.ReadAllText(InWall(id, "Config/appsettings.json")))!;

    private Dictionary<string, string> Files() => Directory.GetFiles(Root, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(Root, f).Replace('\\', '/'), File.ReadAllText);

    private void OldInstallation()
    {
        Write("root/Config/appsettings.json", """
            { "App": { "DisplayWidth": 512 }, "Network": { "Panels": [ { "Host": "10.0.0.1" }, { "Host": "10.0.0.2", "X": 256 } ] },
              "PixTone": { "Host": "10.0.0.9", "HostUrl": "https://10.0.0.3:5001", "Volume": 36, "Panels": [ { "Host": "10.0.0.9", "Name": "kitchen", "Enabled": true } ] },
              "WebServer": { "CertificatePassword": "x" } }
            """);
        Write("root/Config/appsettings.json.backup", "old");
        Write("root/Config/server.pfx", "cert");
        Write("root/Config/.share_key", "key");
        Write("root/Config/nightmode.json", "night");
        Write("root/Data/alarms.json", "alarms");
        Write("root/Data/Layouts/Evening.json", "{ \"Name\": \"Evening\" }");
        Write("root/Data/Extensions/Clock/Clock.dll", "dll");
        Write("root/Data/Fonts/a.bdf", "font");
    }

    [Fact]
    public void The_wall_of_the_host_becomes_one_like_the_others()
    {
        OldInstallation();
        Write("root/Data/Walls/walls.json", """{ "MainName": "Living room", "Walls": [ { "Id": "hall-way", "Name": "Hallway" } ] }""");
        Write("root/Data/Walls/hall-way/Config/appsettings.json", """{ "App": { "DisplayWidth": 384 } }""");
        var before = Files();

        var list = Run(("Network__Host", "10.0.0.7"), ("Network__PanelId", "12345"), ("Network__ColorBits", "12"),
            ("App__DisplayWidth", "300"), ("App__SimulationMode", "false"), ("PATH", "x"), ("Other__Secret", "y"));

        Assert.Equal("living-room", list.DefaultWall);
        Assert.Equal("https://10.0.0.3:5001", list.Address);   // what the panels were told
        Assert.Equal([
            new Wall("living-room", "Living room", HaNames.Original, true),
            new Wall("hall-way", "Hallway", HaNames.For("hall-way"))
        ], list.Walls);

        // everything from before is still there, unchanged
        var after = Files();
        foreach (var (name, text) in before) Assert.Equal(text, after[name]);

        Assert.Equal([
            "Config/.share_key", "Config/appsettings.json", "Config/nightmode.json", "Data/Layouts/Evening.json", "Data/alarms.json"
        ], after.Keys.Where(f => f.StartsWith("Data/Walls/living-room/")).Select(f => f["Data/Walls/living-room/".Length..])
            .Order(StringComparer.Ordinal));

        var s = Settings("living-room");
        Assert.Equal(512, (int)s["App"]!["DisplayWidth"]!);          // saved beats the environment
        Assert.Equal(128, (int)s["App"]!["DisplayHeight"]!);         // shipped
        Assert.Equal("network", (string?)s["App"]!["OutputMode"]);   // file of the environment
        Assert.False((bool)s["App"]!["SimulationMode"]!);
        Assert.Equal("10.0.0.7", (string?)s["Network"]!["Host"]);
        Assert.Equal("12345", (string?)s["Network"]!["PanelId"]);    // text stays text
        Assert.Equal(12, (int)s["Network"]!["ColorBits"]!);
        Assert.Null(s["WebServer"]);
        Assert.Null(s["PATH"]);
        Assert.Null(s["Other"]);

        // it loads as the options the wall uses, lists included
        var network = new ConfigurationBuilder().AddJsonFile(InWall("living-room", "Config/appsettings.json")).Build()
            .GetSection("Network").Get<NetworkOptions>()!;
        Assert.Equal(["10.0.0.1", "10.0.0.2"], network.StreamTargets().Select(t => t.Host));
        Assert.Equal("kitchen", Assert.Single(s["PixTone"].Deserialize<PixToneOutputService.PixToneOptions>()!.Panels!).Name);
    }

    [Fact]
    public void A_new_installation_gets_one_wall_from_the_environment()
    {
        var list = Run(("Network__Host", "10.0.0.7"));
        Assert.Equal(new Wall("wall-1", "Wall 1", HaNames.Original, true), Assert.Single(list.Walls));
        Assert.Equal("10.0.0.7", (string?)Settings("wall-1")["Network"]!["Host"]);
    }

    [Fact]
    public void It_happens_once()
    {
        OldInstallation();
        var first = Run();
        File.WriteAllText(InWall("wall-1", "Data/alarms.json"), "changed");
        _log.Clear();
        var second = Run(("Network__Host", "10.0.0.8"));
        Assert.Equal(first.Walls, second.Walls);
        Assert.Equal("changed", File.ReadAllText(InWall("wall-1", "Data/alarms.json")));
        Assert.Empty(_log);
    }

    [Theory]
    [InlineData("_new")]     // cut off while copying
    [InlineData("wall-1")]   // cut off before the list was written
    public void An_attempt_that_was_cut_off_starts_anew(string leftover)
    {
        OldInstallation();
        Write($"root/Data/Walls/{leftover}/Data/alarms.json", "half");
        Assert.Equal("wall-1", Run().DefaultWall);
        Assert.Equal("alarms", File.ReadAllText(InWall("wall-1", "Data/alarms.json")));
        Assert.False(Directory.Exists(Path.Combine(Root, "Data", "Walls", "_new")));
    }

    [Fact]
    public void Names_and_ids_do_not_collide()
    {
        Write("root/Data/Walls/walls.json",
            """{ "MainName": "Main wall", "Walls": [ { "Id": "wall-1", "Name": "Old" }, { "Id": "x", "Name": "Wall 1" }, { "Id": "../y", "Name": "Bad" } ] }""");
        Assert.Equal([("wall-1-2", "Wall 1 2"), ("wall-1", "Old"), ("x", "Wall 1")], Run().Walls.Select(w => (w.Id, w.Name)));
    }

    [Fact]
    public void A_damaged_list_is_not_overwritten()
    {
        Write("root/Config/orchestrator.json", "{ broken");
        Assert.Throws<JsonException>(() => Run());
        Assert.Equal("{ broken", File.ReadAllText(Path.Combine(Root, "Config", "orchestrator.json")));
    }
}
