using System.Collections.Concurrent;
using SkiaSharp;
using verpixeld.Configuration;

namespace verpixeld.WebApi;

/// <summary>
///     Pictures for panels without a browser (the ESP32-P4 board, whose hardware decoder takes baseline JPEG
///     only): GET /api/image?src=&amp;w=&amp;h=&amp;fit= for an http(s) address or a path on this host
///     ("/api/media/cover?path=…"), POST /api/image with {src, w, h, fit} for a data URI. The answer is a JPEG
///     of at most w×h ("contain", the default) or exactly w×h cut to fill ("cover"). Station logos (PNG, ICO,
///     SVG-less), YouTube thumbnails (JPEG, WebP) and the covers verpixeld makes all come out the same way.
///     src "@current" (anything may follow, e.g. "@current?title-hash") is the picture of what plays now
///     (/api/media/current-thumbnail); it is not cached.
///     src "@station?name=&amp;favicon=&amp;home=" is a radio station's logo, looked for like the board's cover
///     (StationCover: favicon, the website's icons, else a drawn one), so every tile gets a picture.
/// </summary>
public static class ImageEndpoints
{
    private static ILogger Log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        // Pictures on this host: plain HTTP to itself (with HTTPS on, plain HTTP is redirected unless asked not to).
        SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 4
    }) { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly ConcurrentDictionary<string, (DateTime At, byte[] Jpeg)> Cache = new();
    private static string _self = "http://127.0.0.1:5000";

    public static void MapImageEndpoints(this WebApplication app)
    {
        Log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ImageEndpoints));
        var port = app.Configuration.GetSection(WebServerOptions.SectionName).GetValue("HttpPort", 5000);
        _self = $"http://127.0.0.1:{port}";
        Http.DefaultRequestHeaders.TryAddWithoutValidation("X-Allow-HTTP", "1");
        Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "verpixeld/1.0");

        app.MapGet("/api/image", (string? src, int? w, int? h, string? fit, CancellationToken ct) =>
            Serve(src, w, h, fit, ct));
        app.MapPost("/api/image", (ImageRequest body, CancellationToken ct) =>
            Serve(body.Src, body.W, body.H, body.Fit, ct));
    }

    private static async Task<IResult> Serve(string? src, int? w, int? h, string? fit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(src)) return Results.BadRequest();
        var width = Math.Clamp(w ?? 320, 16, 1280);
        var height = Math.Clamp(h ?? width, 16, 1280);
        var cover = string.Equals(fit, "cover", StringComparison.OrdinalIgnoreCase);
        var key = $"{width}x{height}|{(cover ? 'c' : 'f')}|{(src.Length > 200 ? src.GetHashCode() + ":" + src.Length : src)}";
        var current = src.StartsWith("@current", StringComparison.Ordinal);
        if (!current && Cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(30))
            return Results.File(hit.Jpeg, "image/jpeg");
        try
        {
            var bytes = await LoadAsync(src, ct);
            var jpeg = bytes == null ? null : Encode(bytes, width, height, cover);
            if (jpeg == null) return Results.NotFound();
            if (Cache.Count > 300) Cache.Clear();
            if (!current) Cache[key] = (DateTime.UtcNow, jpeg);
            return Results.File(jpeg, "image/jpeg");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or FormatException or System.Text.Json.JsonException)
        {
            Log.LogDebug("{Source}: {Message}", src.Length > 80 ? src[..80] : src, ex.Message);
            return Results.NotFound();
        }
    }

    private static async Task<byte[]?> LoadAsync(string src, CancellationToken ct)
    {
        if (src.StartsWith("@current", StringComparison.Ordinal))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(
                await Http.GetStringAsync(_self + "/api/media/current-thumbnail", ct));
            return doc.RootElement.TryGetProperty("thumbnail", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String &&
                   t.GetString() is { Length: > 0 } thumb && !thumb.StartsWith("@current", StringComparison.Ordinal)
                ? await LoadAsync(thumb, ct)
                : null;
        }
        if (src.StartsWith("@station?", StringComparison.Ordinal))
        {
            // a radio station's logo: its favicon, else its website's icons, else a drawn cover (StationCover)
            var q = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(src["@station".Length..]);
            var station = new MediaPlayer.RadioStationEntry
            {
                Name = q.TryGetValue("name", out var n) ? n.ToString() : "",
                Favicon = q.TryGetValue("favicon", out var f) ? f.ToString() : "",
                Homepage = q.TryGetValue("home", out var h) ? h.ToString() : "",
            };
            // a good favicon is enough; the website is only read when it is missing, tiny or not a picture
            if (station.Favicon.Length > 0)
            {
                try
                {
                    var fav = await LoadAsync(station.Favicon, ct);
                    if (fav != null)
                    {
                        using var codec = SKCodec.Create(new MemoryStream(fav));
                        if (codec != null && Math.Min(codec.Info.Width, codec.Info.Height) >= 64) return fav;
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
                {
                }
            }
            return await LoadAsync(await MediaPlayer.StationCover.BuildAsync(station, ct), ct);
        }
        if (src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = src.IndexOf(',');
            return comma < 0 ? null : Convert.FromBase64String(src[(comma + 1)..]);
        }
        if (src.StartsWith('/')) src = _self + src;
        if (!src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return null;
        using var response = await Http.GetAsync(src, ct);
        if (!response.IsSuccessStatusCode) return null;
        var data = await response.Content.ReadAsByteArrayAsync(ct);
        return data.Length > 8 << 20 ? null : data;
    }

    internal static byte[]? Encode(byte[] encoded, int width, int height, bool cover, bool enlarge = false)
    {
        using var bmp = SKBitmap.Decode(encoded);
        if (bmp == null || bmp.Width < 1 || bmp.Height < 1) return null;
        SKRect srcRect, dstRect;
        int outW, outH;
        if (cover)
        {
            outW = width;
            outH = height;
            var scale = Math.Max(width / (float)bmp.Width, height / (float)bmp.Height);
            var sw = width / scale;
            var sh = height / scale;
            srcRect = SKRect.Create((bmp.Width - sw) / 2, (bmp.Height - sh) / 2, sw, sh);
            dstRect = SKRect.Create(0, 0, outW, outH);
        }
        else
        {
            var scale = Math.Min(width / (float)bmp.Width, height / (float)bmp.Height);
            if (!enlarge) scale = Math.Min(1f, scale);
            outW = Math.Max(1, (int)Math.Round(bmp.Width * scale));
            outH = Math.Max(1, (int)Math.Round(bmp.Height * scale));
            srcRect = SKRect.Create(0, 0, bmp.Width, bmp.Height);
            dstRect = SKRect.Create(0, 0, outW, outH);
        }
        // The ESP32-P4's hardware decoder takes only whole blocks (it refuses e.g. 182x206): round up to
        // multiples of 16 and centre the picture on the card colour.
        var padW = (outW + 15) / 16 * 16;
        var padH = (outH + 15) / 16 * 16;
        dstRect.Offset((padW - outW) / 2f, (padH - outH) / 2f);
        outW = padW;
        outH = padH;
        var info = new SKImageInfo(outW, outH, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        // Logos with transparency sit on the panel's card colour instead of black.
        surface.Canvas.Clear(new SKColor(0x15, 0x19, 0x23));
        using (var paint = new SKPaint())
        using (var image = SKImage.FromBitmap(bmp))
            surface.Canvas.DrawImage(image, srcRect, dstRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        using var snapshot = surface.Snapshot();
        using var data = snapshot.Encode(SKEncodedImageFormat.Jpeg, 82);
        return data?.ToArray();
    }
}

public record ImageRequest(string? Src, int? W = null, int? H = null, string? Fit = null);
