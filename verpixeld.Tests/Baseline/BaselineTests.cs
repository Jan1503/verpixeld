using System.Text.Json.Nodes;
using CanvasManagement.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using verpixeld.Configuration;
using verpixeld.MediaPlayer.Audio;
using verpixeld.Services;
using verpixeld.Tests.Endpoints;

namespace verpixeld.Tests.Baseline;

[Collection(HostCollection.Name)]
public sealed class BaselineTests(HostFixture host)
{
    /// <summary>The panels, Home Assistant automations and scripts call these.</summary>
    [Fact]
    public void Every_route_of_a_wall_is_still_there() => BaselineFile.Check("routes.txt", host.Routes());

    /// <summary>A changed id leaves a dead entity in Home Assistant and breaks dashboards and automations.</summary>
    [Fact]
    public async Task Home_Assistant_sees_the_same_devices_and_the_wall_the_same_values()
    {
        await using var fake = await FakeHomeAssistant.StartAsync();
        fake.States.Add(FakeHomeAssistant.State("sensor.power", "120.5", ("unit_of_measurement", "W"),
            ("friendly_name", "Power"), ("device_class", "power"), ("forecast", new JsonArray(1, 2))));
        fake.History = """[[{"state":"100","last_changed":"2026-01-01T10:00:00+00:00"},{"state":"110","last_changed":"2026-01-01T10:05:00+00:00"}]]""";

        var ha = host.Services.GetRequiredService<HomeAssistantService>();
        var board = host.Services.GetRequiredService<PixToneOutputService>();
        host.Services.GetRequiredService<HaWallDevice>();
        host.Services.GetRequiredService<HaAudioDevice>();
        var notes = new List<HaNotification>();
        var changes = new List<(string, string?, string)>();
        void OnNote(HaNotification n) { lock (notes) notes.Add(n); }
        void OnChange(string id, string? was, string now) { lock (changes) changes.Add((id, was, now)); }
        HomeAssistantBridge.Notification += OnNote;
        ha.StateChanged += OnChange;
        // the audio device is only there with an audio panel
        using var lending = new Timer(_ => board.Lend(WallPanels.None with { Panels = [new WallPanel("127.0.0.1", true, true)] }), null, 0, 1000);
        try
        {
            ha.Apply(new HomeAssistantOptions { Enabled = true, BaseUrl = fake.Url, Token = FakeHomeAssistant.Token });
            List<(string Topic, JsonNode Config)> Configs() => fake.Published
                .Where(p => p.Topic.StartsWith("homeassistant/", StringComparison.Ordinal) && p.Payload.Length > 0)
                .DistinctBy(p => p.Topic).Select(p => (p.Topic, JsonNode.Parse(p.Payload)!)).ToList();
            await Until(() => Configs().Any(c => c.Topic.Contains("_audio_online")) && Configs().Any(c => c.Topic.Contains("verpixeld_brightness")));

            BaselineFile.Check("homeassistant.txt", Configs()
                .Select(c => $"{c.Topic} unique_id={c.Config["unique_id"]} device={c.Config["device"]!["identifiers"]![0]} " +
                             $"command={c.Config["command_topic"]} state={c.Config["state_topic"]}")
                .Concat(fake.Subscribed.Distinct().Select(t => "subscribe " + t))
                .Order(StringComparer.Ordinal));

            // what the tiles on the wall read
            await Until(() => HomeAssistantBridge.TryGet("sensor.power", out _));
            Assert.True(HomeAssistantBridge.Connected);
            HomeAssistantBridge.TryGet("sensor.power", out var power);
            Assert.Equal(("120.5", "W", "Power", "power"), (power.State, power.Unit, power.FriendlyName, power.DeviceClass));
            Assert.Equal("[1,2]", HomeAssistantBridge.Attr("sensor.power", "forecast"));

            // live changes, and the history a graph asks for
            HomeAssistantBridge.RequestHistory("sensor.power");
            await fake.ChangeStateAsync(FakeHomeAssistant.State("sensor.power", "130"), "120.5");
            await Until(() => HomeAssistantBridge.TryGet("sensor.power", out var s) && s.State == "130");
            await Until(() => { lock (changes) return changes.Contains(("sensor.power", "120.5", "130")); });
            await Until(() => HomeAssistantBridge.GetHistory("sensor.power").Length == 3, 40);

            // a notification becomes a toast
            await fake.SendEventAsync(new JsonObject
            {
                ["type"] = "added",
                ["notifications"] = new JsonObject
                {
                    ["n1"] = new JsonObject { ["title"] = "Door", ["message"] = "open", ["notification_id"] = "n1" }
                }
            });
            await Until(() => { lock (notes) return notes.Any(n => n is { Title: "Door", Message: "open", NotificationId: "n1" }); });

            // a lost connection comes back by itself
            fake.Drop();
            await Until(() => fake.Connections >= 2);
            await Until(() => HomeAssistantBridge.Connected);
        }
        finally
        {
            await lending.DisposeAsync();
            board.Lend(WallPanels.None);
            HomeAssistantBridge.Notification -= OnNote;
            ha.StateChanged -= OnChange;
            ha.Apply(new HomeAssistantOptions { Enabled = false, BaseUrl = fake.Url });
        }
        Assert.False(HomeAssistantBridge.Connected);
        Assert.Empty(HomeAssistantBridge.All());
    }

    private static async Task Until(Func<bool> met, int seconds = 25)
    {
        for (var i = 0; i < seconds * 10 && !met(); i++) await Task.Delay(100);
        Assert.True(met());
    }
}
