using System.Text.Json;

namespace verpixeld.Tests.Endpoints;

/// <summary>The extension on a canvas over HTTP: settings, presets and actions, and who has to hear of a change.</summary>
[Collection(HostCollection.Name)]
public class ExtensionEndpointsTests(HostFixture host) : IAsyncLifetime
{
    private const string Main = "/api/canvas/Main/extension";
    private const string Sample = "Settings Sample";

    public async Task InitializeAsync()
    {
        await host.PostJson("/api/layout/apply/fullscreen");
        await Ok(host.PutJson(Main, new { extension = Sample }));
    }

    public Task DisposeAsync() => host.PostJson("/api/layout/apply/fullscreen");

    private static async Task<JsonElement> Ok(Task<JsonElement> request)
    {
        var answer = await request;
        Assert.True(answer.Success(), answer.ToString());
        return answer.TryGetProperty("data", out var data) ? data : default;
    }

    private static async Task<JsonElement> Refused(Task<JsonElement> request)
    {
        var answer = await request;
        Assert.False(answer.Success(), answer.ToString());
        return answer;
    }

    private async Task<JsonElement> Settings(string canvas = "Main") =>
        (await Ok(host.GetJson($"/api/canvas/{canvas}/extension"))).GetProperty("settings");

    [Fact]
    public async Task One_answer_says_everything()
    {
        var view = await Ok(host.GetJson(Main));

        Assert.Equal("Main", view.Str("canvas"));
        Assert.Equal("Calm", view.GetProperty("settings").Str("Mode"));
        var extension = view.GetProperty("extension");
        Assert.Equal(Sample, extension.Str("displayName"));
        Assert.Equal(["quiet", "loud"], extension.GetProperty("presets").EnumerateArray().Select(p => p.Str("id")));
        Assert.Equal(10, extension.GetProperty("presets")[1].GetProperty("values").GetProperty("Speed").GetInt32());
        var speed = extension.GetProperty("parameters").EnumerateArray().Single(p => p.Str("name") == "Speed");
        Assert.Equal((1, 10, "Scalar"), (speed.GetProperty("minValue").GetInt32(), speed.GetProperty("maxValue").GetInt32(), speed.Str("kind")));
        Assert.Equal("Motion", speed.Str("group"));
        var actions = extension.GetProperty("actions").EnumerateArray().ToDictionary(a => a.Str("name")!, a => a.GetProperty("hidden").GetBoolean());
        Assert.Equal(new Dictionary<string, bool> { ["Faster"] = false, ["Break"] = true }, actions);
    }

    [Fact]
    public async Task Settings_presets_and_actions_answer_with_the_new_values()
    {
        var changed = await Ok(host.PatchJson(Main + "/settings", new { Speed = 4, ShowSeconds = false }));
        Assert.Equal(4, changed.GetProperty("settings").GetProperty("Speed").GetInt32());

        var preset = (await Ok(host.PostJson(Main + "/presets/loud"))).GetProperty("settings");
        Assert.Equal((10, "Fast", false), (preset.GetProperty("Speed").GetInt32(), preset.Str("Mode"), preset.GetProperty("ShowSeconds").GetBoolean()));

        var action = await Ok(host.PostJson(Main + "/actions/Faster", new { arguments = new[] { 2 } }));
        Assert.Equal(12, action.GetProperty("result").GetInt32());
        Assert.Equal(12, action.GetProperty("settings").GetProperty("Speed").GetInt32());
        Assert.True((await host.Client.PostAsync(Main + "/actions/Faster", null)).IsSuccessStatusCode); // no body at all
    }

    [Fact]
    public async Task A_restart_keeps_the_settings()
    {
        await Ok(host.PatchJson(Main + "/settings", new { Speed = 4 }));
        var before = (await Ok(host.GetJson(Main))).GetProperty("startedAt").GetDateTime();

        var after = await Ok(host.PostJson(Main + "/restart"));

        Assert.True(after.GetProperty("startedAt").GetDateTime() > before);
        Assert.Equal(4, after.GetProperty("settings").GetProperty("Speed").GetInt32());
        await Refused(host.PostJson("/api/canvas/Nowhere/extension/restart"));
    }

    [Fact]
    public async Task Reset_brings_every_default_back()
    {
        await Ok(host.PatchJson(Main + "/settings", new { Speed = 4, ShowSeconds = false }));

        var reset = (await Ok(host.Delete(Main + "/settings"))).GetProperty("settings");

        Assert.Equal((1, true), (reset.GetProperty("Speed").GetInt32(), reset.GetProperty("ShowSeconds").GetBoolean()));
        Assert.Equal(reset.ToString(), (await Settings()).ToString());
    }

    [Fact]
    public async Task A_refusal_names_every_field_and_changes_nothing()
    {
        var answer = await Refused(host.PatchJson(Main + "/settings", new Dictionary<string, object> { ["Speed"] = 99, ["Nothing"] = 1, ["ShowSeconds"] = false }));

        Assert.Equal(["Nothing", "Speed"], answer.GetProperty("detail").EnumerateObject().Select(p => p.Name).Order());
        Assert.True((await Settings()).GetProperty("ShowSeconds").GetBoolean());
    }

    [Fact]
    public async Task What_is_not_there_is_refused()
    {
        await Refused(host.PostJson(Main + "/presets/nothing"));
        await Refused(host.PostJson(Main + "/actions/ToString"));
        await Refused(host.PutJson(Main, new { extension = "No such thing" }));
        await Refused(host.PutJson("/api/canvas/HaToast/extension", new { extension = Sample }));
        await Refused(host.PutJson(Main, new { extension = Sample, settings = new { Speed = 99 } }));
        await Ok(host.GetJson(Main)); // and what ran still runs

        await Ok(host.Delete(Main));
        await Refused(host.GetJson(Main));
        await Refused(host.PatchJson(Main + "/settings", new { Speed = 2 }));
    }

    [Fact]
    public async Task The_state_of_the_wall_tells_of_a_change()
    {
        async Task<int> Revision() => (await Ok(host.GetJson("/api/state"))).GetProperty("contents").EnumerateArray()
            .Single(c => c.Str("canvas") == "Main").GetProperty("settings").GetInt32();

        var before = await Revision();
        await Ok(host.PatchJson(Main + "/settings", new { Speed = 3 }));
        Assert.Equal(before + 1, await Revision());
    }

    [Fact]
    public async Task Changes_survive_a_resize_and_a_saved_layout()
    {
        var scene = "Settings " + Guid.NewGuid().ToString("N")[..6];
        try
        {
            await Ok(host.PatchJson(Main + "/settings", new { Color = "#FF00FF00", Entries = new[] { new { Text = "a", Size = 3 } } }));
            await Ok(host.PostJson(Main + "/presets/loud"));
            await Ok(host.PutJson("/api/canvas/Main/bounds", new { x = 0, y = 0, width = 192, height = 96 }));
            await Same();

            await Ok(host.PostJson("/api/layout/save", new { name = scene, overrideGlobalBrightness = false }));
            await host.PostJson("/api/layout/apply/fullscreen");
            await Ok(host.PostJson($"/api/layout/load/{Uri.EscapeDataString(scene)}"));
            await Same();
        }
        finally
        {
            await host.Client.DeleteAsync($"/api/layout/saved/{Uri.EscapeDataString(scene)}");
        }

        async Task Same()
        {
            var settings = await Settings();
            Assert.Equal(("#FF00FF00", 10, "Fast"), (settings.Str("Color"), settings.GetProperty("Speed").GetInt32(), settings.Str("Mode")));
            Assert.Equal("a", settings.GetProperty("Entries")[0].Str("Text"));
        }
    }

    [Fact]
    public async Task The_item_on_display_stays_it_when_the_list_changes()
    {
        const string rotation = "/api/canvas/RotMove/rotation";
        async Task<int> Shown() => (await Ok(host.GetJson(rotation))).GetProperty("activeIndex").GetInt32();
        async Task<int> Speed() => (await Settings("RotMove")).GetProperty("Speed").GetInt32();
        await host.PostJson("/api/canvas/create", new { name = "RotMove", x = 0, y = 0, width = 64, height = 32, zOrder = 50 });
        try
        {
            foreach (var speed in new[] { 2, 3, 4 })
                await Ok(host.PostJson(rotation + "/add-extension", new { extension = Sample, settings = new { Speed = speed } }));
            await host.PostJson(rotation + "/apply-step?index=1");

            await host.PostJson(rotation + "/move-step?index=1&dir=-1");
            Assert.Equal((0, 3), (await Shown(), await Speed()));
            await Ok(host.PatchJson("/api/canvas/RotMove/extension/settings", new { Speed = 9 })); // belongs to the item that moved

            await host.PostJson(rotation + "/move-step?index=1&dir=-1"); // the other one moves past it
            Assert.Equal(1, await Shown());
            await host.PostJson(rotation + "/duplicate-step?index=0");
            Assert.Equal((2, 9), (await Shown(), await Speed()));
            await host.PostJson(rotation + "/remove-step?index=0");
            Assert.Equal((1, 9), (await Shown(), await Speed()));

            await host.PostJson(rotation + "/remove-step?index=1"); // now the one on display
            Assert.Equal((1, 4), (await Shown(), await Speed()));
            await host.PostJson(rotation + "/apply-step?index=0");
            Assert.Equal(2, await Speed());
        }
        finally
        {
            await host.PostJson("/api/canvas/RotMove/remove");
        }
    }

    [Fact]
    public async Task An_item_of_a_rotation_keeps_what_is_changed_while_it_shows()
    {
        const string rotation = "/api/canvas/RotSet/rotation";
        await host.PostJson("/api/canvas/create", new { name = "RotSet", x = 0, y = 0, width = 64, height = 32, zOrder = 50 });
        try
        {
            await Ok(host.PostJson(rotation + "/add-extension", new { extension = Sample }));
            await Ok(host.PostJson(rotation + "/add-extension", new { extension = Sample, settings = new { Speed = 7 } }));
            await Refused(host.PostJson(rotation + "/add-extension", new { extension = Sample, settings = new { Speed = 70 } }));

            await host.PostJson(rotation + "/apply-step?index=0");
            await Ok(host.PostJson("/api/canvas/RotSet/extension/presets/loud"));
            await host.PostJson(rotation + "/apply-step?index=1");
            Assert.Equal(7, (await Settings("RotSet")).GetProperty("Speed").GetInt32());
            await host.PostJson(rotation + "/apply-step?index=0");
            Assert.Equal("Fast", (await Settings("RotSet")).Str("Mode"));
        }
        finally
        {
            await host.PostJson("/api/canvas/RotSet/remove");
        }
    }
}
