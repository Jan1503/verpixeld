using verpixeld.Configuration;
using verpixeld.Services;

namespace verpixeld.Tests;

public class ImageCorrectionTests
{
    [Fact]
    public void Neutral_colour_temperature_changes_nothing()
    {
        var c = new ImageCorrectionService(new ImageCorrectionOptions());
        Assert.Equal(6500, c.Kelvin);
        Assert.False(c.Active);
        Assert.Equal((1.0, 1.0, 1.0), ImageCorrectionService.TemperatureFactors(6500));
    }

    [Fact]
    public void Warmer_lowers_blue_colder_lowers_red_and_nothing_goes_above_the_gain()
    {
        var c = new ImageCorrectionService(new ImageCorrectionOptions { GainR = 0.9, Kelvin = 3500 });
        Assert.True(c.Active);
        Assert.Equal(0.9, c.EffectiveGainR, 3);          // red is the top channel when warm
        Assert.True(c.EffectiveGainB < c.EffectiveGainG);
        Assert.True(c.EffectiveGainG < 1.0);

        var (r, g, b) = ImageCorrectionService.TemperatureFactors(9000);
        Assert.Equal(1.0, b, 3);
        Assert.True(r < g && g < 1.0);
    }

    [Fact]
    public void Kelvin_is_kept_in_range()
    {
        var c = new ImageCorrectionService(new ImageCorrectionOptions());
        c.Set("none", 2.2, 1, 1, 1, 1, 1, 100);
        Assert.Equal(ImageCorrectionService.MinKelvin, c.Kelvin);
        c.Set("none", 2.2, 1, 1, 1, 1, 1, 50000);
        Assert.Equal(ImageCorrectionService.MaxKelvin, c.Kelvin);
    }
}
