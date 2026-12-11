using RPiRgbLEDMatrix;
using verpixeld.Hardware;

namespace verpixeld.Tests;

public class RgbMatrixUploadTests
{
    [Fact]
    public void PackRgb_swaps_the_channels_and_skips_the_row_padding()
    {
        // 2x2 pixels, 12 bytes per row: 8 of pixels, 4 of padding.
        byte[] bgra =
        [
            1, 2, 3, 255, 4, 5, 6, 255, 99, 99, 99, 99,
            7, 8, 9, 255, 10, 11, 12, 255, 99, 99, 99, 99
        ];
        var rgb = new Color[4];

        RgbMatrixRenderer.PackRgb(bgra, 12, 2, 2, rgb);

        Assert.Equal([(3, 2, 1), (6, 5, 4), (9, 8, 7), (12, 11, 10)],
            rgb.Select(c => ((int)c.R, (int)c.G, (int)c.B)));
    }
}
