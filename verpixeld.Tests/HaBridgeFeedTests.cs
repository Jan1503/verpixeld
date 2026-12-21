using System.Text.Json.Nodes;
using CanvasManagement.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using verpixeld.Common;
using verpixeld.Services;
using verpixeld.Tests.Baseline;
using verpixeld.Tests.Endpoints;

namespace verpixeld.Tests;

/// <summary>What the dashboard on the wall asks for comes from Home Assistant, and again when it changes there.</summary>
[Collection(HostCollection.Name)]
public class HaBridgeFeedTests
{
    [Fact]
    public async Task Dashboards_forecasts_and_history_are_fetched_when_something_asks_for_them()
    {
        await using var fake = await FakeHomeAssistant.StartAsync();
        fake.States.Add(FakeHomeAssistant.State("sensor.power", "12.34", ("unit_of_measurement", "W")));
        fake.Entities.Add(new JsonObject { ["entity_id"] = "sensor.power",
            ["options"] = new JsonObject { ["sensor"] = new JsonObject { ["display_precision"] = 1 } } });
        fake.Entities.Add(new JsonObject { ["entity_id"] = "sensor.meter",
            ["options"] = new JsonObject { ["sensor"] = new JsonObject { ["suggested_display_precision"] = 3 } } });
        fake.Dashboards["wall-board"] = Board("One");
        fake.Forecast.Add(new JsonObject { ["datetime"] = "2030-01-02T11:00:00+00:00", ["condition"] = "snowy", ["temperature"] = 1, ["templow"] = -4.5 });
        fake.History = """[[{"state":"1","last_changed":"2030-01-01T10:00:00+00:00"},{"state":"2","last_changed":"2030-01-01T11:00:00+00:00"}]]""";

        HomeAssistantBridge.Clear();
        var ha = new HomeAssistantService(new HomeAssistantOptions { Enabled = true, BaseUrl = fake.Url, Token = FakeHomeAssistant.Token },
            [], NullLogger<HomeAssistantService>.Instance);
        using var feed = new HaBridgeFeed(ha, NullLogger<HaBridgeFeed>.Instance);
        await feed.StartAsync(default);
        ha.Start();
        try
        {
            await Until(() => HomeAssistantBridge.Dashboards.Count == 2);
            Assert.Equal(new HaDashboardInfo("wall-board", "The wall-board"), HomeAssistantBridge.Dashboards[1]);
            Assert.Equal("de", HomeAssistantBridge.Language);

            Assert.Null(HomeAssistantBridge.Dashboard("wall-board"));
            await Until(() => HomeAssistantBridge.Dashboard("wall-board")?.Json?.Contains("One") == true);
            await Until(() => HomeAssistantBridge.Dashboard("missing")?.Error?.Contains("missing") == true);

            fake.Dashboards["wall-board"] = Board("Two");
            await fake.SendEventAsync(new JsonObject { ["event_type"] = "lovelace_updated",
                ["data"] = new JsonObject { ["url_path"] = "wall-board", ["mode"] = "storage" } });
            await Until(() => HomeAssistantBridge.Dashboard("wall-board")?.Json?.Contains("Two") == true);
            await Until(() => HomeAssistantBridge.DashboardViews.GetValueOrDefault("wall-board", []).SequenceEqual([new HaViewInfo("Two", "Two")]));

            await Until(() => HomeAssistantBridge.Forecast("weather.home", "daily").Count == 1);
            Assert.Equal(("snowy", -4.5), (HomeAssistantBridge.Forecast("weather.home", "daily")[0].Condition, HomeAssistantBridge.Forecast("weather.home", "daily")[0].Low));

            HomeAssistantBridge.RequestHistory("sensor.power", 24);
            await Until(() => HomeAssistantBridge.GetHistory("sensor.power").Length >= 2);
            await Until(() => HomeAssistantBridge.Precisions.GetValueOrDefault("sensor.power") == 1);
            Assert.False(HomeAssistantBridge.Precisions.ContainsKey("sensor.meter"));
        }
        finally
        {
            ha.Stop();
            await feed.StopAsync(default);
            HomeAssistantBridge.Clear();
            HomeAssistantBridge.Language = "en";
        }
    }

    [Fact]
    public async Task Rooms_and_energy_come_from_home_assistant()
    {
        await using var fake = await FakeHomeAssistant.StartAsync();
        fake.Floors.Add(new JsonObject { ["floor_id"] = "up", ["name"] = "Up", ["level"] = 1 });
        fake.Areas.Add(new JsonObject { ["area_id"] = "bath", ["name"] = "Bath", ["floor_id"] = "up", ["temperature_entity_id"] = "sensor.warm" });
        fake.Entities.Add(new JsonObject { ["entity_id"] = "sensor.warm", ["area_id"] = "bath", ["entity_category"] = "diagnostic" });
        fake.Entities.Add(new JsonObject { ["entity_id"] = "sensor.hidden", ["area_id"] = "bath", ["hidden_by"] = "user" });
        fake.Energy = new JsonObject
        {
            ["energy_sources"] = new JsonArray(
                new JsonObject { ["type"] = "grid", ["stat_energy_from"] = "sensor.in", ["stat_energy_to"] = null, ["stat_rate"] = "sensor.net" },
                new JsonObject { ["type"] = "gas", ["stat_energy_from"] = "sensor.gas" }),
            ["device_consumption"] = new JsonArray(new JsonObject { ["stat_consumption"] = "supplier:pump", ["name"] = "Pump" },
                new JsonObject { ["stat_consumption"] = "sensor.part", ["included_in_stat"] = "supplier:pump" })
        };
        static JsonArray Rows(params (int Minutes, double Change)[] rows) => new(rows.Select(r => (JsonNode)new JsonObject
            { ["start"] = new DateTimeOffset(DateTime.Today.AddMinutes(r.Minutes)).ToUnixTimeMilliseconds(), ["change"] = r.Change }).ToArray());
        fake.Statistics["5minute"] = new JsonObject { ["sensor.in"] = Rows((0, 0.1), (55, 0.2), (60, 0.5)) };
        fake.Statistics["hour"] = new JsonObject { ["supplier:pump"] = Rows((0, 2)) };

        HomeAssistantBridge.Clear();
        var ha = new HomeAssistantService(new HomeAssistantOptions { Enabled = true, BaseUrl = fake.Url, Token = FakeHomeAssistant.Token },
            [], NullLogger<HomeAssistantService>.Instance);
        using var feed = new HaBridgeFeed(ha, NullLogger<HaBridgeFeed>.Instance);
        await feed.StartAsync(default);
        ha.Start();
        try
        {
            await Until(() => HomeAssistantBridge.Rooms.Count == 1 && HomeAssistantBridge.Places.Count == 1);
            Assert.Equal(new HaRoom("bath", "Bath", 1, "sensor.warm", Floor: "Up"), HomeAssistantBridge.Rooms[0]);
            Assert.Equal(new HaPlace("bath", null, true), HomeAssistantBridge.Places["sensor.warm"]);
            Assert.Null(HomeAssistantBridge.Energy);

            HomeAssistantBridge.WantEnergy();
            await Until(() => HomeAssistantBridge.EnergyHours.Count == 2);
            Assert.Equal(new HaEnergyPart("sensor.in", Rate: "sensor.net"), Assert.Single(HomeAssistantBridge.Energy!.Grid));
            Assert.Equal("Pump", Assert.Single(HomeAssistantBridge.Energy.Devices).Name);
            Assert.Equal((0.3, 0.5), (Math.Round(HomeAssistantBridge.EnergyHours["sensor.in"][0], 3), HomeAssistantBridge.EnergyHours["sensor.in"][1]));
            Assert.Equal(2, HomeAssistantBridge.EnergyHours["supplier:pump"][0]);
        }
        finally
        {
            ha.Stop();
            await feed.StopAsync(default);
            HomeAssistantBridge.Clear();
            HomeAssistantBridge.Language = "en";
        }
    }

    [Theory]
    [InlineData("not_found", true)]
    [InlineData("unknown_command", false)]
    public async Task Only_energy_that_was_never_set_up_is_empty(string code, bool empty)
    {
        await using var fake = await FakeHomeAssistant.StartAsync();
        fake.EnergyError = code;
        var ha = new HomeAssistantService(new HomeAssistantOptions { Enabled = true, BaseUrl = fake.Url, Token = FakeHomeAssistant.Token },
            [], NullLogger<HomeAssistantService>.Instance);
        ha.Start();
        try
        {
            await Until(() => ha.Connected);
            // While Home Assistant starts it does not know the command yet; that is no empty dashboard to keep for minutes.
            Assert.Equal(empty ? HaEnergyPrefs.None : null, await ha.EnergyPrefsAsync());
        }
        finally
        {
            ha.Stop();
        }
    }

    [Fact]
    public void Energy_settings_of_older_versions_are_understood()
    {
        using var old = System.Text.Json.JsonDocument.Parse("""
            {"energy_sources":[{"type":"grid","flow_from":[{"stat_energy_from":"day"},{"stat_energy_from":"night"}],"flow_to":[{"stat_energy_to":"out"}],"power":[{"stat_rate":"net"}]},
              {"type":"battery","stat_energy_from":"b1","stat_energy_to":"b2","power_config":{"stat_rate_inverted":"rate"},"stat_soc":"soc"}],"device_consumption":[]}
            """);
        var prefs = HaEnergyPrefs.Parse(old.RootElement);
        Assert.Equal([new("day", "out", "net", false, null, null, null, null), new("night", null, null, false, null, null, null, null)], prefs.Grid);
        Assert.Equal([new("b1", "b2", "rate", true, null, null, "soc", null)], prefs.Battery);
        Assert.Equal(["day", "out", "night", "b1", "b2"], prefs.Statistics);
        Assert.Empty(HaEnergyPrefs.Parse(default).Grid);
    }

    [Fact]
    public void Views_that_show_nothing_are_not_offered()
    {
        var views = HaBridgeFeed.ViewsOf("""
            {"views":[{"title":"Cam","path":"cam","cards":[{"type":"custom:frigate-card","cameras":[{"camera_entity":"camera.x"}]}]},
             {"title":"Sub","subview":true,"cards":[{"type":"tile","entity":"sensor.a"}]}, {"title":"Empty"},
             {"title":"House","path":"house","cards":[{"type":"tile","entity":"sensor.a"}]},
             {"sections":[{"cards":[{"type":"clock"}]}]}]}
            """);
        Assert.Equal([new HaViewInfo("House", "house"), new HaViewInfo("3", "3")], views);
        Assert.Empty(HaBridgeFeed.ViewsOf("{}"));
    }

    private static JsonObject Board(string title) => new()
    {
        ["views"] = new JsonArray(new JsonObject { ["title"] = title,
            ["cards"] = new JsonArray(new JsonObject { ["type"] = "tile", ["entity"] = "sensor.power" }) })
    };

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(100);
        Assert.True(done());
    }
}
