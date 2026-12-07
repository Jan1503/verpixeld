using SkiaSharp;
using verpixeld.WebApi;
using Xunit;

namespace verpixeld.Tests;

public class CameraMjpegTests
{
    private static byte[] Jpeg(int seed)
    {
        using var bmp = new SKBitmap(64, 48);
        var rnd = new Random(seed);
        for (int y = 0; y < 48; y++)
        for (int x = 0; x < 64; x++)
            bmp.SetPixel(x, y, new SKColor((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256)));
        using var data = bmp.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    [Fact]
    public void JpegEnd_FindsEachPictureInAStream()
    {
        var a = Jpeg(1);
        var b = Jpeg(2);
        var all = a.Concat(b).ToArray();
        Assert.Equal(a.Length, CameraEndpoints.JpegEnd(all, 0, all.Length));
        Assert.Equal(all.Length, CameraEndpoints.JpegEnd(all, a.Length, all.Length));
    }

    [Fact]
    public void JpegEnd_WaitsForMoreData()
    {
        var a = Jpeg(3);
        for (int cut = 3; cut < a.Length; cut += 97)
            Assert.Equal(-1, CameraEndpoints.JpegEnd(a, 0, cut));
    }

    [Fact]
    public void JpegEnd_RejectsGarbage()
    {
        var bad = new byte[] { 0xFF, 0xD8, 0x12, 0x34, 0x56, 0x78, 0x9A };
        Assert.Equal(-2, CameraEndpoints.JpegEnd(bad, 0, bad.Length));
    }
}
