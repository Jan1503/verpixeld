using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using PixPlane;
using verpixeld.Configuration;
using verpixeld.Hardware;

namespace verpixeld.Tests;

public class RgbStreamerTests
{
    private const int W = 48, H = 32; // 4608 bytes: three full fragments and one of 288 bytes

    private sealed class Receiver : IDisposable
    {
        public readonly UdpClient Udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        public IPEndPoint From = new(IPAddress.Any, 0);
        public int Port => ((IPEndPoint)Udp.Client.LocalEndPoint!).Port;

        public List<byte[]> Read(int count)
        {
            Udp.Client.ReceiveTimeout = 2000;
            var list = new List<byte[]>();
            while (list.Count < count) list.Add(Udp.Receive(ref From));
            return list;
        }

        public void Answer(byte type, byte[] datagram) =>
            Udp.Send([.. "VPXD"u8, type, datagram[4], datagram[5]], 7, From);

        public void Dispose() => Udp.Dispose();
    }

    private static byte[] Picture(byte b, byte g, byte r)
    {
        var p = new byte[W * H * 4];
        for (var i = 0; i < p.Length; i += 4) (p[i], p[i + 1], p[i + 2], p[i + 3]) = (b, g, r, 255);
        return p;
    }

    private static int U16(byte[] d, int at) => BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(at));

    [Fact]
    public void Sends_the_whole_picture_then_only_what_changed()
    {
        using var rx = new Receiver();
        using var tx = new RgbStreamer("127.0.0.1", rx.Port, W, H);
        var picture = Picture(1, 2, 3);
        tx.SendFrameBgra(picture, W * 4);

        var first = rx.Read(4);
        Assert.All(first, d => Assert.Equal("VPXR"u8.ToArray(), d[..4]));
        Assert.Equal([0, 1, 2, 3], first.Select(d => U16(d, 6)));
        Assert.All(first, d => Assert.Equal((4, W, H, 1), (U16(d, 8), U16(d, 10), U16(d, 12), (int)d[14])));
        Assert.Equal([1456, 1456, 1456, 16 + 288], first.Select(d => d.Length));
        Assert.Equal(new byte[] { 3, 2, 1 }, first[0][16..19]); // RGB on the wire

        rx.Answer(0x04, first[0]);
        picture[^2] = 200; // red of the last pixel
        tx.SendFrameBgra(picture, W * 4);
        var second = Assert.Single(rx.Read(1));
        Assert.Equal((3, 1, 0), (U16(second, 6), U16(second, 8), (int)second[14]));
        Assert.Equal(200, second[^3]);
        Assert.Equal((U16(first[0], 4) + 1) & 0xFFFF, U16(second, 4));
        Assert.Equal((1, 0), (tx.Acks, tx.AckTimeouts));
    }

    [Fact]
    public void Counts_what_it_sent_and_what_came_back()
    {
        using var rx = new Receiver();
        using var tx = new RgbStreamer("127.0.0.1", rx.Port, W, H);
        var picture = Picture(1, 2, 3);
        tx.SendFrameBgra(picture, W * 4);
        rx.Answer(0x04, rx.Read(4)[0]);
        tx.SendFrameBgra(picture, W * 4);   // acked, nothing changed: not sent

        var stats = tx.GetStats();
        Assert.Equal((1L, 1L, 0L, 1L), (stats.Frames, stats.Acks, stats.AckTimeouts, stats.Unchanged));
        Assert.Null(stats.PacingMbps);   // a receiver gets bursts
        Assert.True(stats.FlowControl);
    }

    [Fact]
    public void Sends_everything_again_when_the_receiver_asks()
    {
        using var rx = new Receiver();
        using var tx = new RgbStreamer("127.0.0.1", rx.Port, W, H);
        var picture = Picture(1, 2, 3);
        tx.SendFrameBgra(picture, W * 4);
        var first = rx.Read(4);
        rx.Answer(0x03, first[0]);
        rx.Answer(0x04, first[0]);
        tx.SendFrameBgra(picture, W * 4);
        Assert.All(rx.Read(4), d => Assert.Equal(1, d[14]));
        Assert.Equal(1, tx.KeyRequests);
    }

    [Fact]
    public void Comes_back_after_the_receiver_was_away()
    {
        using var rx = new Receiver();
        using var tx = new RgbStreamer("127.0.0.1", rx.Port, W, H);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (tx.Online && DateTime.UtcNow < until) tx.SendFrameBgra(Picture(1, 2, 3), W * 4);
        Assert.False(tx.Online);

        while (!tx.Online && DateTime.UtcNow < until.AddSeconds(5))
        {
            tx.WaitReady();
            tx.SendFrameBgra(Picture(1, 2, 3), W * 4);
            if (rx.Udp.Available > 0) rx.Answer(0x04, rx.Read(1)[0]);
            Thread.Sleep(5);
        }

        Assert.True(tx.Online);
    }

    [Fact]
    public void A_receiver_keeps_its_own_size_on_the_wall()
    {
        var panels = new List<NetworkPanelTarget>
        {
            new() { Host = "10.0.0.1", X = 0 },
            new() { Host = "10.0.0.2", X = 256, Y = 0, Width = 384, Height = 192, Rgb = true }
        };
        Assert.Equal((640, 192), NetworkWall.Measure(panels));
        var target = new NetworkOptions { Panels = panels }.StreamTargets()[1];
        Assert.Equal((384, 192, true), (target.Width, target.Height, target.Rgb));
        Assert.Equal((64, 32), NetworkWall.Measure([new() { Host = "10.0.0.3", Width = 64, Height = 32 }]));
    }

    [Fact]
    public void The_crop_has_the_panels_size()
    {
        const int w = 20, h = 10;
        var src = new byte[w * h * 4];
        for (var i = 0; i < src.Length; i += 4) src[i] = (byte)(i / 4);
        var panel = new NetworkPanelTarget { Host = "x", X = 16, Y = 8, Width = 8, Height = 4 };
        var dst = new byte[8 * 4 * 4];
        NetworkMatrixRenderer.CropBgra(src, w * 4, w, h, panel, dst);
        Assert.Equal(8 * w + 16, dst[0]);
        Assert.Equal(9 * w + 19, dst[8 * 4 + 3 * 4]);
        Assert.Equal(0, dst[4 * 4]);      // right of the picture
        Assert.Equal(0, dst[2 * 8 * 4]);  // below it
    }
}
