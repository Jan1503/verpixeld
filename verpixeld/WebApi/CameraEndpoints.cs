using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Connections.Features;

namespace verpixeld.WebApi;

/// <summary>
///     A camera as MJPEG for panels that cannot decode H.264 (the ESP32-P4 decodes JPEG in hardware):
///     GET /api/cams/mjpeg?src=&lt;go2rtc stream&gt;&amp;w=1280&amp;fps=20&amp;q=8 (q: JPEG quantizer, 2 best ... 20;
///     8 keeps a picture near 55 KB, so a panel on Wi-Fi gets about 15 per second). ffmpeg reads go2rtc's RTSP restream and
///     sends multipart JPEGs (multipart/x-mixed-replace) for as long as the panel stays connected. go2rtc's own
///     stream.mjpeg stays empty for H.264 cameras, and its frame.jpeg waits for the next key frame.
///     ffmpeg's pictures are read as fast as they come and only the newest one goes out: a panel slower than the
///     stream skips pictures. Copying ffmpeg's output straight through made ffmpeg wait for the panel, RTSP piled up
///     behind it and the picture fell further and further behind (30 s and more over Wi-Fi).
///     The restream base comes from VERPIXELD_CAM_RTSP (default rtsp://host.docker.internal:8554, Frigate's
///     go2rtc on the NAS, like the House View extension).
/// </summary>
public static partial class CameraEndpoints
{
    private static ILogger Log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,80}$")]
    private static partial Regex StreamName();

    public static void MapCameraEndpoints(this WebApplication app)
    {
        Log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CameraEndpoints));
        app.MapGet("/api/cams/mjpeg", async (HttpContext ctx, string? src, int? w, int? fps, int? q) =>
        {
            if (src == null || !StreamName().IsMatch(src))
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsync("src must be a go2rtc stream name");
                return;
            }
            var width = Math.Clamp(w ?? 1280, 160, 1920);
            var rate = Math.Clamp(fps ?? 20, 1, 30);
            var quality = Math.Clamp(q ?? 8, 2, 20);
            var rtsp = (Environment.GetEnvironmentVariable("VERPIXELD_CAM_RTSP") ?? "rtsp://host.docker.internal:8554").TrimEnd('/');
            var args = string.Create(CultureInfo.InvariantCulture,
                $"-hide_banner -loglevel error -rtsp_transport tcp -fflags nobuffer -flags low_delay -i {rtsp}/{src} -an " +
                $"-vf \"scale='min({width},iw)':-2,fps={rate}\" -c:v mjpeg -q:v {quality} -flush_packets 1 -f mjpeg pipe:1");
            var psi = new ProcessStartInfo("ffmpeg", args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var p = Process.Start(psi);
            if (p == null)
            {
                ctx.Response.StatusCode = 500;
                return;
            }
            var err = p.StandardError.ReadToEndAsync();
            // what the kernel holds for a slow panel is old picture too: about two pictures, not megabytes
            try
            {
                var sock = ctx.Features.Get<IConnectionSocketFeature>()?.Socket;
                if (sock != null) sock.SendBufferSize = 160 * 1024;
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ObjectDisposedException or NotSupportedException)
            {
            }
            ctx.Response.ContentType = "multipart/x-mixed-replace; boundary=frame";
            ctx.Response.Headers.CacheControl = "no-store";
            Log.LogInformation("Camera {Src} as MJPEG ({Width} px, {Fps} fps) for {Client}", src, width, rate,
                ctx.Connection.RemoteIpAddress);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            var latest = new LatestFrame();
            var reader = Task.Run(() => ReadFrames(p.StandardOutput.BaseStream, latest, stop.Token));
            long sent = 0, made;
            try
            {
                var seen = 0L;
                while (!stop.IsCancellationRequested)
                {
                    var (frame, serial) = await latest.NextAsync(seen, stop.Token);
                    if (frame == null) break;   // ffmpeg ended
                    seen = serial;
                    var head = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
                        $"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Length}\r\n\r\n"));
                    await ctx.Response.Body.WriteAsync(head, stop.Token);
                    await ctx.Response.Body.WriteAsync(frame, stop.Token);
                    await ctx.Response.Body.WriteAsync("\r\n"u8.ToArray(), stop.Token);
                    await ctx.Response.Body.FlushAsync(stop.Token);
                    sent++;
                }
            }
            catch (OperationCanceledException)
            {
                // the panel closed the camera
            }
            catch (IOException)
            {
                // the connection broke
            }
            finally
            {
                stop.Cancel();
                try
                {
                    if (!p.HasExited) p.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }
                try
                {
                    await reader;
                }
                catch (Exception)
                {
                    // the reader ends with the process
                }
                made = latest.Count;
            }
            Log.LogInformation("Camera {Src} for {Client} closed: {Sent} of {Made} pictures sent", src,
                ctx.Connection.RemoteIpAddress, sent, made);
            var text = await err;
            if (!string.IsNullOrWhiteSpace(text) && !ctx.RequestAborted.IsCancellationRequested)
                Log.LogWarning("Camera {Src}: ffmpeg says {Error}", src, text.Trim());
        });
    }

    /// <summary>The newest picture from ffmpeg; older ones nobody took are dropped.</summary>
    private sealed class LatestFrame
    {
        private readonly object _gate = new();
        private byte[]? _frame;
        private long _serial;
        private bool _ended;
        private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public long Count => Interlocked.Read(ref _serial);

        public void Set(byte[]? frame)
        {
            TaskCompletionSource s;
            lock (_gate)
            {
                if (frame == null) _ended = true;
                else
                {
                    _frame = frame;
                    _serial++;
                }
                s = _signal;
                _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            s.TrySetResult();
        }

        /// <summary>A picture newer than <paramref name="seen" />; null once ffmpeg has ended.</summary>
        public async Task<(byte[]? Frame, long Serial)> NextAsync(long seen, CancellationToken ct)
        {
            while (true)
            {
                Task wait;
                lock (_gate)
                {
                    if (_serial > seen && _frame != null) return (_frame, _serial);
                    if (_ended) return (null, _serial);
                    wait = _signal.Task;
                }
                await wait.WaitAsync(ct);
            }
        }
    }

    /// <summary>Cuts ffmpeg's JPEGs apart (SOI ... EOI, walking the segments so table data is never taken for EOI).</summary>
    private static async Task ReadFrames(Stream output, LatestFrame latest, CancellationToken ct)
    {
        var buf = new byte[1024 * 1024];
        int n = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (n == buf.Length)
                {
                    if (buf.Length >= 16 * 1024 * 1024) n = 0;   // no end in sight: start over
                    else Array.Resize(ref buf, buf.Length * 2);
                }
                var r = await output.ReadAsync(buf.AsMemory(n), ct);
                if (r <= 0) break;
                n += r;
                int start = 0;
                while (true)
                {
                    int soi = IndexOfSoi(buf, start, n);
                    if (soi < 0)
                    {
                        start = n > 0 && buf[n - 1] == 0xFF ? n - 1 : n;
                        break;
                    }
                    int end = JpegEnd(buf, soi, n);
                    if (end == -2)
                    {
                        start = soi + 2;   // broken: look for the next picture
                        continue;
                    }
                    if (end < 0)
                    {
                        start = soi;
                        break;
                    }
                    latest.Set(buf.AsSpan(soi, end - soi).ToArray());
                    start = end;
                }
                if (start > 0)
                {
                    Buffer.BlockCopy(buf, start, buf, 0, n - start);
                    n -= start;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        finally
        {
            latest.Set(null);
        }
    }

    private static int IndexOfSoi(byte[] b, int from, int n)
    {
        for (int i = from; i + 1 < n; i++)
            if (b[i] == 0xFF && b[i + 1] == 0xD8)
                return i;
        return -1;
    }

    /// <summary>
    ///     The index just past the EOI of the JPEG at <paramref name="soi" />, -1 while it is incomplete, -2 when it is
    ///     broken.
    /// </summary>
    internal static int JpegEnd(byte[] b, int soi, int n)
    {
        int i = soi + 2;
        // marker segments up to the start of scan
        while (true)
        {
            if (i + 4 > n) return -1;
            if (b[i] != 0xFF) return -2;
            byte m = b[i + 1];
            if (m == 0xFF)
            {
                i++;   // fill byte
                continue;
            }
            if (m == 0xD9) return i + 2;
            int len = (b[i + 2] << 8) | b[i + 3];
            i += 2 + len;
            if (m == 0xDA) break;
        }
        // entropy-coded data: FF 00 is a data byte, FF D0..D7 restart markers; any other marker ends it (EOI or
        // another scan of a progressive picture, whose segment is walked like above)
        while (true)
        {
            int k = Array.IndexOf(b, (byte)0xFF, i, Math.Max(0, n - i));
            if (k < 0 || k + 1 >= n) return -1;
            byte m = b[k + 1];
            if (m == 0x00 || (m >= 0xD0 && m <= 0xD7) || m == 0xFF)
            {
                i = k + (m == 0xFF ? 1 : 2);
                continue;
            }
            if (m == 0xD9) return k + 2;
            if (k + 4 > n) return -1;
            i = k + 2 + ((b[k + 2] << 8) | b[k + 3]);
        }
    }
}
