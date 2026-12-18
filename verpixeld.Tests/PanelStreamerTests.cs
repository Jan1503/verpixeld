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

    /// <summary>A panel that takes frames and acknowledges them, and answers the probes on port 7778.</summary>
    private sealed class AckingPanel : IDisposable
    {
        private readonly UdpClient _data, _probe;
        private int _frames;

        public AckingPanel(string address)
        {
            _data = new UdpClient(new IPEndPoint(IPAddress.Parse(address), 7777));
            _data.Client.ReceiveBufferSize = 1 << 22;
            _probe = new UdpClient(new IPEndPoint(IPAddress.Parse(address), 7778));
            Run(_data, (d, from) =>
            {
                if ((d[3] & 2) == 0 || !Alive) return;   // the last datagram of a frame
                if (AckEvery > 0 && ++_frames % AckEvery == 0) _data.Send([.. "VPXD"u8, 0x04, d[0]], 6, from);
            });
            Run(_probe, (_, from) => { if (Alive) _probe.Send([.. "VPXD"u8, 0x02], 5, from); });
        }

        public volatile bool Alive = true;
        public volatile int AckEvery = 1;

        private static void Run(UdpClient udp, Action<byte[], IPEndPoint> got) => new Thread(() =>
        {
            while (true)
                try
                {
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    got(udp.Receive(ref from), from);
                }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (udp.Client == null) return; }
        }) { IsBackground = true }.Start();

        public void Dispose()
        {
            _data.Dispose();
            _probe.Dispose();
        }
    }

    private static void Send(PanelStreamer tx, double seconds)
    {
        var until = Environment.TickCount64 + (long)(seconds * 1000);
        byte grey = 0;
        while (Environment.TickCount64 < until)
        {
            tx.SendFrameBgra(Picture(grey += 40), W * 4);
            Thread.Sleep(1);
        }
    }

    [Fact]
    public void A_restart_of_the_panel_does_not_slow_it_down_but_losses_do()
    {
        using var panel = new AckingPanel("127.0.0.77");
        using var tx = new PanelStreamer(new PanelStreamOptions { Host = "127.0.0.77", TargetMbps = 60, ColorBits = 14 });
        Send(tx, 1.5);
        Assert.True(tx.GetStats().FlowControl);
        var before = tx.GetStats().CeilingMbps ?? 95;

        panel.Alive = false;      // power gone
        Send(tx, 2);
        panel.AckEvery = 8;       // back, but busy with its intro
        panel.Alive = true;
        Send(tx, 3);
        panel.AckEvery = 1;
        Send(tx, 1);
        Assert.True((tx.GetStats().CeilingMbps ?? 95) >= before, $"{before} -> {tx.GetStats().CeilingMbps}");
    }

    [Fact]
    public void Losses_without_a_restart_lower_the_speed()
    {
        using var panel = new AckingPanel("127.0.0.78");
        using var tx = new PanelStreamer(new PanelStreamOptions { Host = "127.0.0.78", TargetMbps = 60, ColorBits = 14 });
        Send(tx, 1.5);
        panel.AckEvery = 2;
        Send(tx, 3);
        Assert.True(tx.GetStats().CeilingMbps < 80, $"{tx.GetStats().CeilingMbps}");
    }

    [Fact]
    public void A_host_is_required() =>
        Assert.Throws<ArgumentException>(() => new PanelStreamer(new PanelStreamOptions()));
}
