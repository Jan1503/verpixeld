using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PixTone;
using Xunit;

namespace verpixeld.Tests;

/// <summary>The pacing tests measure time, so nothing else runs beside them.</summary>
[CollectionDefinition(nameof(PixTonePumpTests), DisableParallelization = true)]
public sealed class PacingCollection;

[Collection(nameof(PixTonePumpTests))]
public class PixTonePumpTests
{
    /// <summary>A source that delivers a burst, stalls, then delivers the rest (like YouTube through FFmpeg).</summary>
    private sealed class StallingStream(int firstBytes, int restBytes, TimeSpan stall) : Stream
    {
        private int _given;
        private bool _stalled;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_given >= firstBytes + restBytes) return 0;
            if (_given >= firstBytes && !_stalled)
            {
                _stalled = true;
                await Task.Delay(stall, ct);
            }
            var limit = _given < firstBytes ? firstBytes - _given : firstBytes + restBytes - _given;
            var n = Math.Min(buffer.Length, limit);
            buffer.Span[..n].Clear();
            _given += n;
            return n;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _given; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_redundant_board_gets_each_packet_again_three_later_without_flags()
    {
        using var rx = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)rx.Client.LocalEndPoint!).Port;
        using var sender = new PixToneSender("127.0.0.1", port);
        sender.SetRedundant("127.0.0.1", 23, port);   // 23 ms: three packets
        var pcm = new byte[PixToneProtocol.PcmBytes];
        for (var i = 0; i < 6; i++) sender.Submit(pcm);

        var got = new List<(uint Seq, ushort Flags)>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (got.Count < 9)
        {
            var r = await rx.ReceiveAsync(cts.Token);
            got.Add((BitConverter.ToUInt32(r.Buffer, 4), BitConverter.ToUInt16(r.Buffer, 12)));
        }
        // 0 1 2 3 0' 4 1' 5 2': each copy right after the packet three later, the first copy without its flag.
        Assert.Equal(new uint[] { 0, 1, 2, 3, 0, 4, 1, 5, 2 }, got.Select(g => g.Seq).ToArray());
        Assert.Equal(PixToneProtocol.FlagDiscontinuity, got[0].Flags);
        Assert.Equal(0, got[4].Flags);
    }

    [Fact]
    public async Task A_stalling_source_does_not_stall_the_stream()
    {
        using var rx = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)rx.Client.LocalEndPoint!).Port;
        const int bytesPerSecond = 48000 * 4;
        // 1 s right away, then a 600 ms stall (longer than the old pipe reserve), then 1 s more.
        using var source = new StallingStream(bytesPerSecond, bytesPerSecond, TimeSpan.FromMilliseconds(600));
        using var sender = new PixToneSender("127.0.0.1", port);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // Received on a thread of its own: on a small CI machine the thread pool can be busy with other
        // tests, and a late receiver measured its own delay instead of the sender's.
        var gaps = new List<double>();
        rx.Client.ReceiveTimeout = 200;
        var receive = new Thread(() =>
        {
            var watch = Stopwatch.StartNew();
            var last = -1.0;
            var from = new IPEndPoint(IPAddress.Any, 0);
            while (!cts.IsCancellationRequested)
            {
                try { rx.Receive(ref from); }
                catch (SocketException) { continue; }
                var now = watch.Elapsed.TotalMilliseconds;
                if (last >= 0) gaps.Add(now - last);
                last = now;
            }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        receive.Start();
        await sender.PumpAsync(source, cts.Token);
        await Task.Delay(100);
        cts.Cancel();
        receive.Join();

        Assert.True(gaps.Count > 200, $"only {gaps.Count} packets");
        // Packets every 7.5 ms; the stall falls inside the read-ahead, so no gap near 600 ms.
        Assert.True(gaps.Max() < 100, $"longest gap {gaps.Max():0} ms");
    }
}
