using System.Net;
using System.Net.Sockets;
using PixPlane;

namespace verpixeld.Tests;

public class PanelStreamerTests
{
    private const int W = 256, H = 128;

    private static byte[] Picture(byte grey)
    {
        var p = new byte[W * H * 4];
        for (var i = 0; i < p.Length; i += 4) (p[i], p[i + 1], p[i + 2], p[i + 3]) = (grey, grey, grey, 255);
        return p;
    }

    private static int Drain(UdpClient rx)
    {
        var n = 0;
        while (rx.Available > 0)
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            rx.Receive(ref from);
            n++;
        }
        return n;
    }

    [Fact]
    public void The_same_picture_is_neither_packed_again_nor_sent_but_a_colour_change_is()
    {
        using var rx = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        rx.Client.ReceiveBufferSize = 1 << 20;
        var port = ((IPEndPoint)rx.Client.LocalEndPoint!).Port;
        using var tx = new PanelStreamer(new PanelStreamOptions { Host = "127.0.0.1", Port = port, TargetMbps = 400, MaxMbps = 400 });

        var picture = Picture(100);
        tx.SendFrameBgra(picture, W * 4);
        Thread.Sleep(50);
        Assert.True(Drain(rx) > 100);   // the first frame is a key with every fragment

        tx.SendFrameBgra(picture, W * 4);
        Thread.Sleep(50);
        Assert.Equal(0, Drain(rx));
        Assert.Equal((1L, 1L), (tx.GetStats().Frames, tx.GetStats().Unchanged));

        tx.UpdateColor(new PanelColorSettings { Brightness = 0.5 });
        tx.SendFrameBgra(picture, W * 4);
        Thread.Sleep(50);
        Assert.True(Drain(rx) > 0);
        Assert.Equal(2L, tx.GetStats().Frames);
    }

    [Fact]
    public void A_host_is_required() =>
        Assert.Throws<ArgumentException>(() => new PanelStreamer(new PanelStreamOptions()));
}
