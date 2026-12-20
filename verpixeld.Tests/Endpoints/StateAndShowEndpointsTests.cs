using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using verpixeld.Interfaces;
using verpixeld.Layout;
using verpixeld.Services;
using verpixeld.WebApi;

namespace verpixeld.Tests.Endpoints;

/// <summary>The state in one piece, as a stream, and what lies over the layout for a while.</summary>
[Collection(HostCollection.Name)]
public sealed class StateAndShowEndpointsTests(HostFixture host) : IAsyncLifetime
{
    private WebApplication _pictures = null!;
    private string Picture => _pictures.Urls.First() + "/picture.png";

    public async Task InitializeAsync()
    {
        using var bitmap = new SKBitmap(40, 10);
        bitmap.Erase(SKColors.Red);
        var png = bitmap.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _pictures = builder.Build();
        _pictures.MapGet("/picture.png", () => Results.Bytes(png, "image/png"));
        _pictures.MapGet("/text", () => "no picture");
        await _pictures.StartAsync();
        await host.PostJson("/api/layout/apply/fullscreen");
    }

    public async Task DisposeAsync()
    {
        await host.Delete("/api/show");
        await _pictures.DisposeAsync();
    }

    private async Task<JsonElement> State() => (await host.GetJson("/api/state")).GetProperty("data");
    private async Task<JsonElement> Shown() => (await State()).GetProperty("show");
    private CanvasManagement.Canvas? Canvas =>
        host.Services.GetRequiredService<IDisplayLayoutManager>().GetCanvas(ShowService.CanvasName);

    private static async Task Until(Func<Task<bool>> met)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await met()) return;
            await Task.Delay(100);
        }
        Assert.Fail("did not happen");
    }

    [Fact]
    public async Task A_picture_lies_over_the_layout_until_its_time_is_up()
    {
        Assert.Equal(JsonValueKind.Null, (await Shown()).ValueKind);
        var answer = await host.PostJson("/api/show", new { image = Picture, title = "Door", seconds = 2 });
        Assert.True(answer.Success(), answer.ToString());
        var shown = await Shown();
        Assert.Equal(("image", "Door"), (shown.Str("kind"), shown.Str("title")));
        Assert.InRange(shown.GetProperty("until").GetDateTime(), DateTime.UtcNow, DateTime.UtcNow.AddSeconds(2));
        Assert.Equal((384, 192), (Canvas!.Width, Canvas.Height));
        await Until(async () => (await Shown()).ValueKind == JsonValueKind.Null);
        Assert.Null(Canvas);
    }

    [Fact]
    public async Task It_is_not_saved_with_a_layout_and_outlives_the_schedule_but_not_a_choice()
    {
        const string name = "Show test";
        var loader = host.Services.GetRequiredService<ILayoutLoaderService>();
        var layouts = host.Services.GetRequiredService<LayoutStorageManager>();
        try
        {
            await host.PostJson("/api/show", new { image = Picture });
            Assert.True((await host.PostJson("/api/layout/save", new { name })).Success());
            var layout = layouts.LoadLayout(name)!;
            Assert.DoesNotContain(ShowService.CanvasName, layout.Canvases.Keys);

            await loader.LoadLayoutAsync(layout, "SCHEDULER");
            await Until(() => Task.FromResult(Canvas != null));
            Assert.Equal("image", (await Shown()).Str("kind"));

            await host.PostJson($"/api/layout/load/{Uri.EscapeDataString(name)}");
            await Until(async () => (await Shown()).ValueKind == JsonValueKind.Null);
            Assert.Null(Canvas);
        }
        finally
        {
            await host.Delete($"/api/layout/saved/{Uri.EscapeDataString(name)}");
        }
    }

    [Fact]
    public async Task What_cannot_be_shown_leaves_nothing_behind()
    {
        foreach (var body in new object[]
                 {
                     new { }, new { image = "file:///etc/passwd" }, new { image = _pictures.Urls.First() + "/text" },
                     new { cameras = new[] { "concat:a|b" } }, new { extension = "There is none" }, new { image = Picture, seconds = -1 }
                 })
            Assert.False((await host.PostJson("/api/show", body)).Success(), JsonSerializer.Serialize(body));
        Assert.Null(Canvas);
        Assert.False((await host.Delete("/api/show")).GetProperty("data").GetProperty("ended").GetBoolean());
    }

    [Fact]
    public async Task It_covers_canvases_that_lie_very_high()
    {
        await host.PostJson("/api/canvas/create", new { name = "High", x = 0, y = 0, width = 8, height = 8, zOrder = 400 });
        await host.PostJson("/api/show", new { image = Picture });
        Assert.True(Canvas!.ZOrder > 400);
        await host.Delete("/api/show");
        await host.PostJson("/api/canvas/High/remove");
        await host.PostJson("/api/show", new { image = Picture });
        Assert.Equal(335, Canvas!.ZOrder);
    }

    [Fact]
    public async Task A_canvas_removed_in_Studio_ends_it()
    {
        await host.PostJson("/api/show", new { image = Picture });
        await host.PostJson($"/api/canvas/{ShowService.CanvasName}/remove");
        await Until(async () => (await Shown()).ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task The_stream_starts_with_everything_and_tells_changes()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var stream = await host.Client.GetStreamAsync("/api/state/events", cancel.Token);
        using var reader = new StreamReader(stream);

        var first = await Read();
        Assert.Equal("idle", first.GetProperty("media").Str("state"));
        Assert.True(first.GetProperty("light").TryGetProperty("nightActive", out _));
        await host.PostJson("/api/show", new { image = Picture, title = "Door" });
        while ((await Read()).GetProperty("show").ValueKind == JsonValueKind.Null) { }

        async Task<JsonElement> Read()
        {
            while (true)
            {
                var line = await reader.ReadLineAsync(cancel.Token);
                if (line!.StartsWith("data: ", StringComparison.Ordinal)) return JsonDocument.Parse(line[6..]).RootElement.Clone();
            }
        }
    }

    [Fact]
    public async Task The_wall_says_its_name_and_toasts_stay_as_long_as_asked()
    {
        Assert.True((await host.PostJson("/api/identify")).Success());
        Assert.True((await host.PostJson("/api/homeassistant/toast", new { message = "Done", seconds = 90 })).Success());
        Assert.False((await host.PostJson("/api/homeassistant/toast", new { message = "Done", seconds = 0 })).Success());
    }

    [Fact]
    public async Task The_queue_takes_addresses_of_files_only()
    {
        Assert.False((await host.PostJson("/api/music/queue", new { url = "file:///etc/passwd" })).Success());
        Assert.False((await host.PostJson("/api/music/queue", new { title = "no address" })).Success());
    }

    [Fact]
    public void Only_a_jump_of_the_position_is_news()
    {
        var at = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        WallState.MediaState Media(string state, double position, int seconds) =>
            new(state, false, false, null, "Film", null, null, 100, position, at.AddSeconds(seconds), true, 40, false, null);
        Assert.False(StateEndpoints.Jumped(Media("playing", 10, 0), Media("playing", 40, 30)));
        Assert.True(StateEndpoints.Jumped(Media("playing", 10, 0), Media("playing", 80, 30)));
        Assert.False(StateEndpoints.Jumped(Media("paused", 10, 0), Media("paused", 10, 30)));
    }

    [Fact]
    public void Addresses_are_safe_for_a_command_line_and_the_log()
    {
        Assert.Equal("rtsp://u:p@cam.test/a%22%20-f%20x", ShowService.Address("rtsp://u:p@cam.test/a\" -f x", "rtsp"));
        var line = FfmpegFrameStreamer.Masked(ShowService.CameraArguments("rtsp://u:p@cam.test/live?token=abc&x=1", 10, 10));
        Assert.Contains("rtsp://***@cam.test/live?token=***&x=1", line);
    }
}
