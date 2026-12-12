using System.Net;
using System.Net.Sockets;
using PixTone;
using Xunit;

namespace verpixeld.Tests;

public class AudioPanelsTests
{
    [Theory]
    [InlineData(0, 160)]
    [InlineData(160, 160)]
    [InlineData(200, 240)]
    [InlineData(240, 240)]
    [InlineData(320, 480)]
    [InlineData(1280, 480)]
    public void Widths_snap_to_what_the_boards_take(int asked, int expected) =>
        Assert.Equal(expected, PanelWidths.Normalize(asked));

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

    [Fact]
    public async Task A_running_stream_changes_its_boards_at_once()
    {
        using var a = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.1"), 0));
        var port = ((IPEndPoint)a.Client.LocalEndPoint!).Port;
        using var b = new UdpClient(new IPEndPoint(IPAddress.Parse("127.0.0.3"), port));
        using var sender = new PixToneSender("127.0.0.1", port);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var pcm = new byte[PixToneProtocol.PcmBytes];

        sender.Submit(pcm);
        var first = (await a.ReceiveAsync(cts.Token)).Buffer;
        sender.SetTargets(["127.0.0.3"], port);
        sender.Submit(pcm);
        var second = (await b.ReceiveAsync(cts.Token)).Buffer;
        Assert.NotEqual(first, second);   // it goes on, it does not start again
        sender.SetTargets([], port);
        sender.Submit(pcm);
        await Task.Delay(50);
        Assert.Equal((0, 0), (a.Available, b.Available));
    }

    [Theory]
    [InlineData("{\"kind\":\"verpixeld-audio\",\"board\":\"p4\",\"ver\":\"p4-0.2.0\",\"wifi\":\"10.0.0.5\",\"rssi\":-42,\"lan\":\"\"}", "p4", "wifi", -42)]
    [InlineData("{\"kind\":\"verpixeld-audio\",\"ver\":\"35-5.8\",\"link\":1,\"spd\":100}", "", "lan", 0)]
    [InlineData("{\"kind\":\"verpixeld-audio\",\"board\":\"linux\",\"rssi\":-61,\"wifi\":\"10.0.0.5\"}", "linux", "wifi", -61)]
    [InlineData("{\"kind\":\"verpixeld-audio\",\"board\":\"linux\"}", "linux", "", 0)]
    public void Status_tells_board_and_link(string json, string board, string link, int rssi)
    {
        Assert.True(AudioDiscovery.TryParseStatusJson(json, "10.0.0.5", "http", out var b));
        Assert.Equal(board, b.Board);
        Assert.Equal(link, b.Link);
        Assert.Equal(rssi, b.Rssi);
    }

    [Fact]
    public void Width_zero_stays_automatic()
    {
        Assert.Equal(0, PanelWidths.NormalizeSetting(0));
        Assert.Equal(160, PanelWidths.NormalizeSetting(100));
        Assert.Equal(480, PanelWidths.NormalizeSetting(999));
    }
}
