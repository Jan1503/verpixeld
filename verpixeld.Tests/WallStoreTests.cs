using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using verpixeld.Configuration;
using verpixeld.Walls;

namespace verpixeld.Tests;

public sealed class WallStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "walls-" + Guid.NewGuid().ToString("N"));
    private string Config => Path.Combine(_root, "Config");
    private string Data => Path.Combine(_root, "Data");
    private WallStore Open() => new(Path.Combine(Data, "Walls"), Config, Data);

    public WallStoreTests()
    {
        Directory.CreateDirectory(Config);
        Directory.CreateDirectory(Data);
    }

    public void Dispose() => Directory.Delete(_root, true);

    private static IConfiguration MainConfig(params (string, string?)[] values) => new ConfigurationBuilder()
        .AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Item1, v.Item2))).Build();

    private static NetworkPanelTarget Panel => new() { Host = "10.0.0.5", PanelId = "abc", Width = 384, Height = 192, Rgb = true };

    [Fact]
    public void A_new_wall_has_its_own_settings()
    {
        File.WriteAllText(Path.Combine(Config, "network_shares.json"), "[1]");
        var store = Open();
        var wall = store.Add("  Küche oben ", Panel, MainConfig(
            ("HomeAssistant:Enabled", "true"), ("HomeAssistant:Token", "t"), ("ImageCorrection:Gamma", "2.4"),
            ("Network:Panels:0:Host", "10.0.0.1"), ("Network:Panels:1:Host", "10.0.0.2"),
            ("PixTone:Panels:0:Host", "10.0.0.3"), ("App:DisplayWidth", "512"), ("PATH", "secret")));

        Assert.Equal(new Wall("kueche-oben", "Küche oben"), wall);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(store.FolderOf(wall.Id), "Config", "appsettings.json")))!;
        Assert.Equal("10.0.0.5", (string?)Assert.Single(json["Network"]!["Panels"]!.AsArray())!["Host"]);
        Assert.Equal(384, (int)json["App"]!["DisplayWidth"]!);
        Assert.Equal("network", (string?)json["App"]!["OutputMode"]);
        Assert.Equal(2.4, (double)json["ImageCorrection"]!["Gamma"]!);
        Assert.Equal("t", (string?)json["HomeAssistant"]!["Token"]);
        Assert.False((bool)json["HomeAssistant"]!["Toast"]!["Enabled"]!);
        Assert.Null(json["PixTone"]!["Panels"]);
        Assert.Null(json["PATH"]);
        Assert.True(File.Exists(Path.Combine(store.FolderOf(wall.Id), "Config", "network_shares.json")));
        Assert.Equal(["10.0.0.5"], store.HostsOf(wall.Id));

        // it reads back as the options the host uses
        var options = new ConfigurationBuilder().AddJsonFile(Path.Combine(store.FolderOf(wall.Id), "Config", "appsettings.json")).Build()
            .GetSection("Network").Get<NetworkOptions>()!;
        var target = Assert.Single(options.StreamTargets());
        Assert.Equal((384, 192, true), (target.Width, target.Height, target.Rgb));
    }

    [Fact]
    public void The_list_survives_a_restart()
    {
        var store = Open();
        var a = store.Add("Hallway", null, MainConfig());
        store.Rename(a.Id, "Hall");
        store.RenameMain("Office");
        store.Add("Hallway", null, MainConfig());
        var again = Open();
        Assert.Equal("Office", again.MainName);
        Assert.Equal([new Wall("hallway", "Hall"), new Wall("hallway-2", "Hallway")], again.All);
        Assert.Throws<ArgumentException>(() => again.Add("hall", null, MainConfig()));
        Assert.Throws<ArgumentException>(() => again.Add(" ", null, MainConfig()));
        Assert.Throws<KeyNotFoundException>(() => again.Rename("../x", "x"));
    }

    [Fact]
    public void Removing_keeps_the_files()
    {
        var store = Open();
        var wall = store.Add("Hallway", null, MainConfig());
        File.WriteAllText(Path.Combine(store.FolderOf(wall.Id), "Data", "layout.json"), "{}");
        var kept = store.Remove(wall.Id);
        Assert.Empty(store.All);
        Assert.True(File.Exists(Path.Combine(kept, "Data", "layout.json")));
        Assert.Equal("hallway", store.Add("Hallway", null, MainConfig()).Id);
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
        Assert.True(WallScope.ValidId(id));
    }

    [Fact]
    public void Home_Assistant_names_stay_as_they_were()
    {
        Assert.Equal("verpixeld_wall_layout", WallScope.HaId("verpixeld_wall_layout", HaNames.Original));
        Assert.Equal("verpixeld_hall_way_wall_layout", WallScope.HaId("verpixeld_wall_layout", HaNames.For("hall-way")));
        Assert.Equal("verpixeld/wall", WallScope.Topic("wall", HaNames.Original));
        Assert.Equal("verpixeld/walls/hallway/wall", WallScope.Topic("wall", HaNames.For("hallway")));
        Assert.False(WallScope.Managed);
    }
}
