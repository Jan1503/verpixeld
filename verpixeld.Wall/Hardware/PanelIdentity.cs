using System.Collections.Concurrent;
using PixPlane;
using SkiaSharp;

namespace verpixeld.Hardware;

/// <summary>
///     The picture a panel shows when somebody asks which one it is: its number on the wall, name and address.
///     Panels that get the wall's stream show it in between (<see cref="NetworkMatrixRenderer.Show"/>), all others
///     over a stream of their own that ends with a dark panel; a panel keeps its last picture.
/// </summary>
public static class PanelIdentity
{
    private static readonly ConcurrentDictionary<string, bool> Showing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>BGRA without padding. Number 0 means the panel belongs to no wall yet.</summary>
    public static byte[] Draw(int width, int height, int number, string name, string host)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(0, 170, 255), Style = SKPaintStyle.Stroke };
        canvas.Clear(SKColors.Black);
        canvas.DrawRect(0.5f, 0.5f, width - 1, height - 1, paint);

        paint.Style = SKPaintStyle.Fill;
        paint.Color = SKColors.White;
        var pad = height * 0.06f;
        var left = pad;
        if (number > 0)
        {
            var box = Math.Min(height, width * 0.38f);
            Text(number.ToString(), new SKRect(pad, pad, box, height - pad));
            left = box + pad;
        }
        Text(name, new SKRect(left, height * 0.22f, width - pad, height * 0.48f));
        paint.Color = new SKColor(0, 170, 255);
        Text(host, new SKRect(left, height * 0.54f, width - pad, height * 0.78f));
        return bitmap.Bytes;

        // As large as fits, in the middle of the box.
        void Text(string text, SKRect box)
        {
            if (string.IsNullOrEmpty(text)) return;
            using var font = new SKFont(SKTypeface.Default, 100);
            font.MeasureText(text, out var at100);
            font.Size = 100 * Math.Min(box.Width / at100.Width, box.Height / at100.Height);
            font.MeasureText(text, out var size);
            canvas.DrawText(text, box.MidX - size.MidX, box.MidY - size.MidY, SKTextAlign.Left, font, paint);
        }
    }

    /// <summary>Shows the picture on a panel without a stream, then leaves it dark. Asking twice does nothing more.</summary>
    public static async Task ShowAloneAsync(PanelAnnouncement panel, byte[] picture, TimeSpan time, ILogger log)
    {
        if (!Showing.TryAdd(panel.Host, true)) return;
        try
        {
            var (width, height) = Size(panel);
            using IPanelSender sender = panel.Rgb
                ? new RgbStreamer(panel.Host, panel.UdpPort, width, height)
                : new PanelStreamer(new PanelStreamOptions
                {
                    Host = panel.Host, Port = panel.UdpPort, ColorBits = panel.ColorBits,
                    WallWidth = width, WallHeight = height, Color = new PanelColorSettings { Curve = "gamma" }
                });
            var dark = new byte[picture.Length];
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // Both are sent again and again: one lost datagram must not leave half a picture.
            while (clock.Elapsed < time + TimeSpan.FromSeconds(1.5))
            {
                sender.SendFrameBgra(clock.Elapsed < time ? picture : dark, width * 4);
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        catch (Exception e)
        {
            log.LogWarning("identify {Host}: {Message}", panel.Host, e.Message);
        }
        finally
        {
            Showing.TryRemove(panel.Host, out _);
        }
    }

    public static (int Width, int Height) Size(PanelAnnouncement panel) =>
        panel is { Width: > 0, Height: > 0 } ? (panel.Width, panel.Height)
            : (Configuration.NetworkWall.PanelWidth, Configuration.NetworkWall.PanelHeight);
}
