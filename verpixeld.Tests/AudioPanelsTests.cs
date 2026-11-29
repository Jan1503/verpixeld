using System.Net;
using System.Net.Sockets;
using PixTone;
using verpixeld.MediaPlayer.Audio;
using Xunit;

namespace verpixeld.Tests;

public class AudioPanelsTests
{
    [Fact]
    public void Old_single_board_setting_becomes_the_first_panel()
    {
        var o = new PixToneOutputService.PixToneOptions
        {
            Host = "192.168.10.225", Selected = true, PreviewWidth = 240, PanelFollowsWall = true
        };
        var panels = PixToneOutputService.PanelsFrom(o);
        var p = Assert.Single(panels);
        Assert.Equal("192.168.10.225", p.Host);
        Assert.True(p.Enabled);
        Assert.True(p.Audio);
        Assert.Equal(240, p.PreviewWidth);
        Assert.True(p.FollowsWall);
    }

    [Fact]
    public void A_deselected_old_board_stays_known_but_off()
    {
        var panels = PixToneOutputService.PanelsFrom(new PixToneOutputService.PixToneOptions
        {
            Host = "192.168.10.225", Selected = false
        });
        var p = Assert.Single(panels);
        Assert.False(p.Enabled);
        Assert.False(p.Audio);
        Assert.Equal(480, p.PreviewWidth);
    }

    [Fact]
    public void Stored_list_wins_and_is_cleaned()
    {
        var panels = PixToneOutputService.PanelsFrom(new PixToneOutputService.PixToneOptions
        {
            Host = "10.0.0.1",
            Selected = true,
            Panels =
            [
                new AudioPanel { Host = " 10.0.0.2 ", Audio = true, PreviewWidth = 999 },
                new AudioPanel { Host = "10.0.0.2" },                       // duplicate
                new AudioPanel { Host = "not-an-ip" },
                new AudioPanel { Host = "10.0.0.3", Enabled = false, Audio = true, PreviewWidth = 100 }
            ]
        });
        Assert.Equal(["10.0.0.2", "10.0.0.3"], panels.Select(p => p.Host));
        Assert.Equal(480, panels[0].PreviewWidth);
        Assert.Equal(160, panels[1].PreviewWidth);
        Assert.False(panels[1].Audio); // sound needs the panel on
    }

    [Theory]
    [InlineData(0, 160)]
    [InlineData(160, 160)]
    [InlineData(200, 240)]
    [InlineData(240, 240)]
    [InlineData(320, 480)]
    [InlineData(1280, 480)]
    public void Widths_snap_to_what_the_boards_take(int asked, int expected) =>
        Assert.Equal(expected, AudioPanel.NormalizeWidth(asked));

    [Fact]
    public async Task Mirrored_sender_gives_every_board_the_same_packets()
    {
        using var a = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var b = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var portA = ((IPEndPoint)a.Client.LocalEndPoint!).Port;
        var portB = ((IPEndPoint)b.Client.LocalEndPoint!).Port;

        using var sender = new PixToneSender("127.0.0.1", portA);
        sender.AddMirror("127.0.0.1", portB);
        sender.AddMirror("127.0.0.1", portB); // twice: still one copy
        var pcm = new byte[PixToneProtocol.PcmBytes];
        pcm[0] = 42;
        sender.Submit(pcm);
        sender.Submit(pcm);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var gotA = new[] { (await a.ReceiveAsync(cts.Token)).Buffer, (await a.ReceiveAsync(cts.Token)).Buffer };
        var gotB = new[] { (await b.ReceiveAsync(cts.Token)).Buffer, (await b.ReceiveAsync(cts.Token)).Buffer };
        Assert.Equal(gotA[0], gotB[0]);
        Assert.Equal(gotA[1], gotB[1]);
        Assert.NotEqual(gotA[0], gotA[1]); // sequence numbers move on
        Assert.Equal(0, b.Available);
    }
}
