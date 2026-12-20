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
