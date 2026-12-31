using Microsoft.Extensions.Logging.Abstractions;
using PixPlane;
using verpixeld.Configuration;
using verpixeld.Hardware;
using verpixeld.Services;
using verpixeld.Tests.Endpoints;

namespace verpixeld.Tests;

/// <summary>The running wall moves the stream of a silent panel to its new address and saves it.</summary>
[Collection(HostCollection.Name)]
public class PanelFollowerLoopTests
{
    [Fact]
    public async Task A_silent_panel_is_followed_and_the_address_saved()
    {
        var before = File.Exists(AppSettingsStore.ConfigPath) ? await File.ReadAllTextAsync(AppSettingsStore.ConfigPath) : null;
        var network = new NetworkOptions();
        network.SetPanels([
            new NetworkPanelTarget { Host = "127.0.0.21", PanelId = "aa01", Name = "left" },
            new NetworkPanelTarget { Host = "127.0.0.22", PanelId = "aa02", Name = "right", X = 256 }
        ]);
        using var output = new OutputRuntime(new AppOptions { OutputMode = "network" }, new MatrixOptions(), new HdmiOptions(), new SpiOptions(),
            network, new ImageCorrectionService(new ImageCorrectionOptions()), NullLoggerFactory.Instance);
        output.Start();
        var searches = 0;
        using var follower = new PanelFollower(output, NullLogger<PanelFollower>.Instance)
        {
            Every = TimeSpan.FromMilliseconds(50),
            GoneAfter = TimeSpan.FromMilliseconds(200),
            Search = (_, _) =>
            {
                Interlocked.Increment(ref searches);
                return Task.FromResult<IReadOnlyList<PanelAnnouncement>>([new PanelAnnouncement { Id = "AA02", Host = "127.0.0.23" }]);
            }
        };
        try
        {
            await follower.StartAsync(default);
            for (var i = 0; i < 100 && !Streams().Contains("127.0.0.23"); i++) await Task.Delay(50);
            Assert.Equal(["127.0.0.21", "127.0.0.23"], Streams());
            Assert.Equal(256, network.StreamTargets()[1].X);
            await Task.Delay(1000);
            Assert.InRange(searches, 1, 3);   // panels that stay silent are not looked for all the time
            Assert.Contains("127.0.0.23", await File.ReadAllTextAsync(AppSettingsStore.ConfigPath));
        }
        finally
        {
            await follower.StopAsync(default);
            if (before != null) await File.WriteAllTextAsync(AppSettingsStore.ConfigPath, before);
            else File.Delete(AppSettingsStore.ConfigPath);
        }

        string[] Streams() => output.As<NetworkMatrixRenderer>()!.PanelStats().Select(p => p.Host).ToArray();
    }
}
