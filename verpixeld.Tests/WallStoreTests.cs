using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using PixPlane;
using verpixeld.Configuration;
using verpixeld.Orchestrator;
using verpixeld.Walls;

namespace verpixeld.Tests;

public sealed class WallStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "walls-" + Guid.NewGuid().ToString("N"));
    private string Config => Path.Combine(_root, "Config");
    private string Data => Path.Combine(_root, "Data");
    private WallStore Open() => new(new InstallPaths(_root));

    public WallStoreTests()
    {
        Directory.CreateDirectory(Config);
        Directory.CreateDirectory(Data);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static PanelAnnouncement Panel =>
        new() { Host = "10.0.0.5", Id = "abc", Width = 384, Height = 192, ColorBits = PanelAnnouncement.RgbBits };

    [Fact]
    public void A_new_wall_takes_over_what_is_not_about_panels()
    {
        var store = Open();
        var first = store.Add("Living room", null);
        Assert.Equal(new Wall("living-room", "Living room", HaNames.For("living-room"), LocalOutputs: true), first);
        Assert.Equal(first, store.Default);
        var config = Path.Combine(store.FolderOf(first.Id), "Config");
        File.WriteAllText(Path.Combine(config, "network_shares.json"), "[1]");
        File.WriteAllText(Path.Combine(config, "appsettings.json"), """
            { "HomeAssistant": { "Enabled": true, "Token": "t", "Toast": { "Enabled": true } }, "ImageCorrection": { "Gamma": 2.4 },
              "Network": { "ColorBits": 12, "Panels": [ { "Host": "10.0.0.1" } ] }, "PixTone": { "Panels": [ { "Host": "10.0.0.3" } ] },
              "App": { "DisplayWidth": 512, "TargetFps": 50 }, "Sound": {} }
            """);

        var wall = store.Add("  Küche oben ", Panel);
        Assert.Equal(new Wall("kueche-oben", "Küche oben", HaNames.For("kueche-oben")), wall);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(store.FolderOf(wall.Id), "Config", "appsettings.json")))!;
        Assert.Equal("10.0.0.5", (string?)Assert.Single(json["Network"]!["Panels"]!.AsArray())!["Host"]);
        Assert.Equal((384, 50, "network"), ((int)json["App"]!["DisplayWidth"]!, (int)json["App"]!["TargetFps"]!, (string?)json["App"]!["OutputMode"]));
        Assert.Equal(12, (int)json["Network"]!["ColorBits"]!);
        Assert.Equal(2.4, (double)json["ImageCorrection"]!["Gamma"]!);
        Assert.Equal("t", (string?)json["HomeAssistant"]!["Token"]);
        Assert.False((bool)json["HomeAssistant"]!["Toast"]!["Enabled"]!);
        Assert.Null(json["PixTone"]!["Panels"]);
        Assert.Null(json["Sound"]);
        Assert.True(File.Exists(Path.Combine(store.FolderOf(wall.Id), "Config", "network_shares.json")));

        // it reads back as the options the wall uses
        var options = new ConfigurationBuilder().AddJsonFile(Path.Combine(store.FolderOf(wall.Id), "Config", "appsettings.json")).Build()
            .GetSection("Network").Get<NetworkOptions>()!;
        var target = Assert.Single(options.StreamTargets());
        Assert.Equal((384, 192, true, "abc"), (target.Width, target.Height, target.Rgb, target.PanelId));
    }

    [Fact]
    public void The_list_survives_a_restart()
    {
        var store = Open();
        var a = store.Add("Hallway", null);
        store.Rename(a.Id, "Hall");
        store.Add("Hallway", null);
        store.SetDefault("hallway-2");
        store.SetAddress("https://10.0.0.3:5001");
        var again = Open();
        Assert.Equal([("hallway", "Hall"), ("hallway-2", "Hallway")], again.All.Select(w => (w.Id, w.Name)));
        Assert.Equal(("hallway-2", "https://10.0.0.3:5001"), (again.Default!.Id, again.Address));
        Assert.Throws<ArgumentException>(() => again.Add("hall", null));
        Assert.Throws<ArgumentException>(() => again.Add(" ", null));
        Assert.Throws<KeyNotFoundException>(() => again.Rename("../x", "x"));
        Assert.Throws<KeyNotFoundException>(() => again.SetDefault("x"));
    }

    [Fact]
    public void Removing_keeps_the_files_and_passes_the_default_on()
    {
        var store = Open();
        var wall = store.Add("Hallway", null);
        var other = store.Add("Kitchen", null);
        File.WriteAllText(Path.Combine(store.FolderOf(wall.Id), "Data", "layout.json"), "{}");
        var kept = store.Remove(wall.Id);
        Assert.True(File.Exists(Path.Combine(kept, "Data", "layout.json")));
        Assert.Equal(other, store.Default);
        // nobody has the pins, HDMI and SPI any more: the next wall gets them
        Assert.Equal(new Wall("hallway", "Hallway", HaNames.For("hallway"), LocalOutputs: true), store.Add("Hallway", null));

        store.Remove("hallway");
        store.Remove(other.Id);
        Assert.Null(store.Default);
        Assert.Equal("hallway", store.Add("Hallway", null).Id);
        Assert.Equal("hallway", store.Default!.Id);
    }

    [Theory]
    [InlineData("Straße 1", "strasse-1")]
    [InlineData("Café", "cafe")]
    [InlineData("../../etc", "etc")]
    [InlineData("日本", "wall")]
    [InlineData("--a--", "a")]
    public void Ids_are_safe_for_folders_and_addresses(string name, string id)
    {
        Assert.Equal(id, WallStore.IdFrom(name));
        Assert.True(WallProcess.IsValidId(id));
    }

    [Fact]
    public void Home_Assistant_names_stay_as_they_were()
    {
        Assert.Equal("verpixeld_wall_layout", WallScope.HaId("verpixeld_wall_layout", HaNames.Original));
        Assert.Equal("verpixeld_hall_way_wall_layout", WallScope.HaId("verpixeld_wall_layout", HaNames.For("hall-way")));
        Assert.Equal("verpixeld/wall", WallScope.Topic("wall", HaNames.Original));
        Assert.Equal("verpixeld/walls/hallway/wall", WallScope.Topic("wall", HaNames.For("hallway")));
    }
}
