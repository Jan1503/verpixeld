using verpixeld.Configuration;

namespace verpixeld.Tests;

public class NetworkPanelListTests
{
    [Fact]
    public void Empty_list_uses_the_single_host()
    {
        var net = new NetworkOptions { Host = "192.168.1.50", Port = 7777, PanelId = "abc" };
        var targets = net.StreamTargets();
        Assert.Single(targets);
        Assert.Equal("192.168.1.50", targets[0].Host);
        Assert.Equal(7777, targets[0].Port);
        Assert.Equal("abc", targets[0].PanelId);
    }

    [Fact]
    public void Clone_list_drops_blanks_disabled_and_duplicates()
    {
        var net = new NetworkOptions
        {
            Host = "10.0.0.1",
            Panels =
            [
                new NetworkPanelTarget { Host = " 192.168.1.50 ", Port = 7777, PanelId = "aaa", Enabled = true },
                new NetworkPanelTarget { Host = "", Port = 7777, Enabled = true },
                new NetworkPanelTarget { Host = "192.168.1.51", Port = 7777, Enabled = false },
                new NetworkPanelTarget { Host = "192.168.1.50", Port = 7777, PanelId = "dup" },
                new NetworkPanelTarget { Host = "192.168.1.52", Port = 0, PanelId = "bbb" }
            ]
        };

        var targets = net.StreamTargets();
        Assert.Equal(2, targets.Count);
        Assert.Equal("192.168.1.50", targets[0].Host);
        Assert.Equal("aaa", targets[0].PanelId);
        Assert.Equal("192.168.1.52", targets[1].Host);
        Assert.Equal(7777, targets[1].Port);
    }

    [Fact]
    public void SyncPrimary_mirrors_the_first_enabled_panel()
    {
        var net = new NetworkOptions
        {
            Host = "10.0.0.9",
            Panels =
            [
                new NetworkPanelTarget { Host = "192.168.1.50", Port = 7777, PanelId = "one" },
                new NetworkPanelTarget { Host = "192.168.1.51", Port = 7778, PanelId = "two" }
            ]
        };

        net.SyncPrimary();
        Assert.Equal("192.168.1.50", net.Host);
        Assert.Equal(7777, net.Port);
        Assert.Equal("one", net.PanelId);
    }
}

public class NetworkPanelSettingsTests
{
    private static List<NetworkPanelTarget> Read(string json) =>
        verpixeld.WebApi.NetworkConfigEndpoints.ReadPanels(System.Text.Json.JsonDocument.Parse(json).RootElement, "10.0.0.9", 7777, "x");

    [Fact]
    public void An_empty_list_is_taken_as_it_is() => Assert.Empty(Read("""{"panels":[]}"""));

    [Fact]
    public void A_single_host_still_works() => Assert.Equal("10.0.0.9", Assert.Single(Read("""{"host":"10.0.0.9"}""")).Host);

    [Fact]
    public void Removing_every_panel_does_not_bring_the_first_one_back()
    {
        var net = new NetworkOptions();
        net.SetPanels([new NetworkPanelTarget { Host = "192.168.1.50", PanelId = "one", Name = "left" }]);
        Assert.Equal("192.168.1.50", net.Host);
        Assert.Equal("left", Assert.Single(net.StreamTargets()).Name);

        net.SetPanels([]);
        Assert.Empty(net.StreamTargets());
        Assert.Equal("", net.Host);
        Assert.Equal("", net.PanelId);
    }
}

public class PanelFollowerTests
{
    private static NetworkPanelTarget Saved(string id, string host, int x) => new() { PanelId = id, Host = host, Name = id, X = x };
    private static PixPlane.PanelAnnouncement At(string id, string host) => new() { Id = id, Host = host };

    private static string[] After(List<NetworkPanelTarget> panels, params PixPlane.PanelAnnouncement[] found)
    {
        verpixeld.Services.PanelFollower.Follow(panels, found);
        Assert.Equal(panels.Count, new NetworkOptions { Panels = panels }.StreamTargets().Count);   // none got lost
        return panels.Select(p => $"{p.PanelId} {p.X} {p.Host}").ToArray();
    }

    [Fact]
    public void A_panel_with_a_new_address_keeps_its_place() =>
        Assert.Equal(["a 0 10.0.0.9", "b 256 10.0.0.2"],
            After([Saved("a", "10.0.0.1", 0), Saved("b", "10.0.0.2", 256)], At("A", "10.0.0.9"), At("c", "10.0.0.7")));

    [Fact]
    public void Panels_can_swap_their_addresses() =>
        Assert.Equal(["a 0 10.0.0.2", "b 256 10.0.0.1"],
            After([Saved("a", "10.0.0.1", 0), Saved("b", "10.0.0.2", 256)], At("a", "10.0.0.2"), At("b", "10.0.0.1")));

    [Fact]
    public void A_panel_that_is_off_keeps_its_place_when_others_take_its_address() =>
        Assert.Equal(["a 0 10.0.0.2", "b 256 10.0.0.3", "c 512 10.0.0.1"],
            After([Saved("a", "10.0.0.1", 0), Saved("b", "10.0.0.2", 256), Saved("c", "10.0.0.3", 512)], At("a", "10.0.0.2"), At("b", "10.0.0.3")));

    [Fact]
    public void Nothing_moves_when_nobody_was_found()
    {
        List<NetworkPanelTarget> panels = [Saved("a", "10.0.0.1", 0), new() { Host = "10.0.0.2" }];
        Assert.Empty(verpixeld.Services.PanelFollower.Follow(panels, [At("", "10.0.0.5")]));
    }
}

public class PanelSearchTests
{
    private static IReadOnlyList<string> Prefixes(string[] near, params (string Address, string Mask)[] own) =>
        PixPlane.PanelDiscovery.Prefixes(near, own.Select(n => (System.Net.IPAddress.Parse(n.Address), System.Net.IPAddress.Parse(n.Mask))).ToList());

    [Fact]
    public void A_container_searches_the_lan_but_not_its_bridge() =>
        Assert.Equal(["192.168.1."], Prefixes(["192.168.1.20", "::ffff:192.168.1.99", "172.17.0.1", "192.168.1.50"], ("172.17.0.5", "255.255.0.0")));

    [Fact]
    public void Only_private_addresses_are_searched() =>
        Assert.Equal(["10.1.2."], Prefixes(["8.8.8.8", "127.0.0.1", "::1", "nas.local", "", "172.32.0.1", "10.1.2.3"]));

    [Fact]
    public void The_own_small_network_is_searched_too() =>
        Assert.Equal(["192.168.1."], Prefixes(["192.168.1.20"], ("192.168.1.7", "255.255.255.0")));
}

public class PanelIdentityTests
{
    [Theory]
    [InlineData(256, 128, 7)]
    [InlineData(384, 192, 12)]
    [InlineData(64, 32, 0)]
    public void The_picture_fits_the_panel_and_stays_mostly_dark(int width, int height, int number)
    {
        var picture = verpixeld.Hardware.PanelIdentity.Draw(width, height, number, "panel-a1b2c3", "192.168.100.200");
        Assert.Equal(width * height * 4, picture.Length);
        // A panel fully lit draws more current than some supplies give.
        var light = Enumerable.Range(0, width * height).Average(i => picture[i * 4 + 1] / 255.0);
        Assert.InRange(light, 0.02, 0.35);
    }
}
