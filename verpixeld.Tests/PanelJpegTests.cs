using System.Text;
using SkiaSharp;
using verpixeld.Common;
using Xunit;

namespace verpixeld.Tests;

public class PanelJpegTests
{
    [Theory]
    [InlineData("")]
    [InlineData("{\"message\":\"Camera is not ready\"}")]
    public void Bytes_that_are_no_picture_give_none_instead_of_an_exception(string answer)
    {
        var bytes = Encoding.UTF8.GetBytes(answer);
        Assert.Null(PanelJpeg.Decode(bytes));
        Assert.Null(PanelJpeg.Encode(bytes, 640, 360, false, true));
    }

    [Fact]
    public void A_picture_becomes_a_jpeg_in_whole_blocks()
    {
        using var bmp = new SKBitmap(182, 206);
        using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var jpeg = PanelJpeg.Encode(png.ToArray(), 640, 360, false, true);
        Assert.NotNull(jpeg);
        using var back = PanelJpeg.Decode(jpeg);
        Assert.Equal(0, back!.Width % 16);
        Assert.Equal(0, back.Height % 16);
    }
}
