using SkiaSharp;

namespace verpixeld.Common;

/// <summary>Any picture as a JPEG the panels can decode: at most width x height, or exactly that with <c>cover</c>.</summary>
public static class PanelJpeg
{
    /// <summary>
    ///     The picture, or null when the bytes are none: <c>SKBitmap.Decode(byte[])</c> throws then instead of
    ///     returning null.
    /// </summary>
    public static SKBitmap? Decode(byte[] encoded)
    {
        using var data = SKData.CreateCopy(encoded);
        using var codec = SKCodec.Create(data);
        return codec == null ? null : SKBitmap.Decode(codec);
    }

    /// <summary>Null when the bytes are no picture.</summary>
    public static byte[]? Encode(byte[] encoded, int width, int height, bool cover, bool enlarge = false)
    {
        using var bmp = Decode(encoded);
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
