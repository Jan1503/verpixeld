using System.Diagnostics;
using verpixeld.Services;

namespace verpixeld.Tests.Endpoints;

/// <summary>Several items on one canvas in turn, each canvas on its own or all at the same moment.</summary>
[Collection(HostCollection.Name)]
public class RotationEndpointsTests(HostFixture host)
{
    [Theory]
    [InlineData(12000, 1000, 11000)]   // the next multiple
    [InlineData(12000, 6000, 6000)]
    [InlineData(12000, 12000, 12000)]
    [InlineData(12000, 11990, 12010)]  // fired a little early: not twice in a row
    [InlineData(12000, 24003, 11997)]
    public void Synced_switches_are_on_multiples_of_the_interval(long interval, long now, long expected) =>
        Assert.Equal(expected, CanvasRotationService.UntilSyncedSwitch(interval, now));

    private async Task<int> Active(string canvas) =>
        (await host.GetJson($"/api/canvas/{canvas}/rotation")).GetProperty("data").GetProperty("activeIndex").GetInt32();

    private async Task Canvas(string name)
    {
        await host.PostJson("/api/canvas/create", new { name, x = 0, y = 0, width = 64, height = 32, zOrder = 50 });
        for (var i = 0; i < 2; i++) await host.PostJson($"/api/canvas/{name}/rotation/add-extension", new { extension = "Settings Sample" });
        await host.PostJson($"/api/canvas/{name}/rotation/settings", new { enabled = true, intervalSeconds = 2, transition = "Instant", loop = true });
    }

    private async Task<bool> Synced(string canvas) =>
        (await host.GetJson($"/api/canvas/{canvas}/rotation")).GetProperty("data").GetProperty("sync").GetBoolean();

    [Fact]
    public async Task Canvases_switch_at_the_same_moment_when_synced()
    {
        await host.PostJson("/api/layout/apply/fullscreen");
        string[] names = ["RotA", "RotB", "RotC"];
        try
        {
            await Canvas("RotA");
            await Task.Delay(800);
            await Canvas("RotB");
            await host.PostJson("/api/rotations/sync?enabled=true");
            await Canvas("RotC");   // comes later and goes along
            foreach (var name in names) Assert.True(await Synced(name));
            await Task.Delay(200);   // the first item of C

            var clock = Stopwatch.StartNew();
            var before = await Task.WhenAll(names.Select(Active));
            var switched = new long?[names.Length];
            while (switched.Any(s => s == null) && clock.ElapsedMilliseconds < 10000)
            {
                for (var i = 0; i < names.Length; i++)
                    if (switched[i] == null && await Active(names[i]) != before[i]) switched[i] = clock.ElapsedMilliseconds;
                await Task.Delay(10);
            }
            // one that was about to switch may wait for the moment after; the moments are the same
            var apart = switched.Select(s => (s!.Value - switched[0]!.Value) % 2000).Select(d => Math.Min(Math.Abs(d), 2000 - Math.Abs(d)));
            Assert.All(apart, d => Assert.InRange(d, 0, 300));

            await host.PostJson("/api/rotations/sync?enabled=false");
            foreach (var name in names) Assert.False(await Synced(name));
        }
        finally
        {
            foreach (var name in names) await host.PostJson($"/api/canvas/{name}/remove");
        }
    }

    [Fact]
    public async Task Switched_off_in_the_Studio_stays_off()
    {
        await host.PostJson("/api/layout/apply/fullscreen");
        try
        {
            await Canvas("RotOff");
            await host.PostJson("/api/rotations/suspend-all");
            var paused = (await host.GetJson("/api/canvas/RotOff/rotation")).GetProperty("data");
            Assert.Equal((true, false), (paused.GetProperty("enabled").GetBoolean(), paused.GetProperty("isRunning").GetBoolean()));
            await host.PostJson("/api/canvas/RotOff/rotation/settings", new { enabled = false, intervalSeconds = 2, transition = "Fade", loop = true });
            await host.PostJson("/api/rotations/resume-all");
            Assert.False((await host.GetJson("/api/canvas/RotOff/rotation")).GetProperty("data").GetProperty("isRunning").GetBoolean());
        }
        finally
        {
            await host.PostJson("/api/rotations/resume-all");
            await host.PostJson("/api/canvas/RotOff/remove");
        }
    }
}
