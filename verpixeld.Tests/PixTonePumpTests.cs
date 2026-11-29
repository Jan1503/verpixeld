using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using PixTone;
using Xunit;

namespace verpixeld.Tests;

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
    public async Task A_stalling_source_does_not_stall_the_stream()
    {
        using var rx = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)rx.Client.LocalEndPoint!).Port;
        const int bytesPerSecond = 48000 * 4;
        // 1 s right away, then a 600 ms stall (longer than the old pipe reserve), then 1 s more.
        using var source = new StallingStream(bytesPerSecond, bytesPerSecond, TimeSpan.FromMilliseconds(600));
        using var sender = new PixToneSender("127.0.0.1", port);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var gaps = new List<double>();
        var receive = Task.Run(async () =>
        {
            var watch = Stopwatch.StartNew();
            var last = -1.0;
            while (!cts.IsCancellationRequested)
            {
                try { await rx.ReceiveAsync(cts.Token); }
                catch (OperationCanceledException) { return; }
                var now = watch.Elapsed.TotalMilliseconds;
                if (last >= 0) gaps.Add(now - last);
                last = now;
            }
        });
        await sender.PumpAsync(source, cts.Token);
        await Task.Delay(100);
        cts.Cancel();
        await receive;

        Assert.True(gaps.Count > 200, $"only {gaps.Count} packets");
        // Packets every 7.5 ms; the stall falls inside the read-ahead, so no gap near 600 ms.
        Assert.True(gaps.Max() < 100, $"longest gap {gaps.Max():0} ms");
    }
}
