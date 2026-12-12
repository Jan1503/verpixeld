using CanvasManagement;
using Microsoft.Extensions.Logging.Abstractions;
using verpixeld.Layout;
using verpixeld.Services;

namespace verpixeld.Tests;

public class NightModeWallOffTests
{
    private static NightModeManager Create(CanvasManager canvases, string dir)
    {
        var night = new NightModeManager(canvases, NullLogger<NightModeManager>.Instance, dir);
        night.UpdateConfiguration(new NightModeConfiguration
        {
            Enabled = true, StartTime = "00:00", EndTime = "23:59", NightBrightness = 0.3, DayBrightness = 0.3,
            TransitionMinutes = 0
        });
        return night;
    }

    [Fact]
    public void Schedule_leaves_a_wall_that_was_switched_off_dark()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var canvases = new CanvasManager(64, 32);
        using var night = Create(canvases, dir);

        night.WallOff = true;
        canvases.Brightness = 0f;
        night.ForceUpdate();

        Assert.Equal(0f, canvases.Brightness);
        Assert.True(night.WallOff);
    }

    [Fact]
    public void A_brightness_set_elsewhere_ends_the_switched_off_state()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var canvases = new CanvasManager(64, 32);
        using var night = Create(canvases, dir);

        night.WallOff = true;
        canvases.Brightness = 0.8f;
        night.ForceUpdate();

        Assert.False(night.WallOff);
        Assert.Equal(0.3f, canvases.Brightness, 2);
    }

    [Fact]
    public void A_dimmed_wall_stays_so_until_day_and_night_change()
    {
        var canvases = new CanvasManager(64, 32);
        using var night = Create(canvases, Directory.CreateTempSubdirectory().FullName);
        Assert.Equal(0.3f, canvases.Brightness, 2);

        night.Dim(0.6);
        night.ForceUpdate();
        Assert.Equal(0.6f, canvases.Brightness, 2);

        night.SwitchWall(false);
        night.Dim(0.4);                              // stays dark, and comes back with it
        night.ForceUpdate();
        Assert.Equal(0f, canvases.Brightness);
        night.SwitchWall(true);
        Assert.Equal(0.4f, canvases.Brightness, 2);

        var day = night.GetConfiguration();
        day.StartTime = day.EndTime;                 // night is over
        night.ForceUpdate();
        Assert.Equal(0.3f, canvases.Brightness, 2);
    }

    [Fact]
    public void Without_a_schedule_a_wall_comes_back_as_it_was()
    {
        var canvases = new CanvasManager(64, 32);
        using var night = Create(canvases, Directory.CreateTempSubdirectory().FullName);
        night.SetEnabled(false);
        Assert.Equal("00:00", night.GetConfiguration().StartTime);
        canvases.Brightness = 0.7f;
        night.SwitchWall(false);
        night.SwitchWall(false);
        night.SwitchWall(true);
        Assert.Equal(0.7f, canvases.Brightness, 2);
    }

    [Fact]
    public void Repeats_differ_only_in_numbers_share_one_key() =>
        Assert.Equal(LogService.RepeatKey("[CAM] down for 12s"), LogService.RepeatKey("[CAM] down for 345s"));
}

public class PanelBrightnessPacketTests
{
    [Fact]
    public void Settings_packet_carries_the_panel_share_in_byte_13()
    {
        var follow = PixTone.PixToneProtocol.SettingsPacket(PixTone.PanelFlags.None, 40, 0, 0, panelBrightness: 30);
        var own = PixTone.PixToneProtocol.SettingsPacket(PixTone.PanelFlags.None, 40, 0, 0);

        Assert.Equal(30, follow[13]);
        Assert.Equal(0xFF, own[13]);
    }
}

public class ExtensionWebFileTests
{
    [Theory]
    [InlineData("setup.html", true)]
    [InlineData("app.min.js", true)]
    [InlineData("../appsettings.json", false)]
    [InlineData("..", false)]
    [InlineData("a/b.html", false)]
    [InlineData("a\b.html", false)]
    [InlineData("", false)]
    public void Only_plain_file_names_are_served(string file, bool ok) =>
        Assert.Equal(ok, verpixeld.WebApi.ExtensionWebFile.IsSafeName(file));

    [Fact]
    public void Only_the_Web_folder_of_an_assembly_is_read() =>
        Assert.Null(verpixeld.WebApi.ExtensionWebFile.Read(typeof(ExtensionWebFileTests).Assembly, "setup.html"));

    [Fact]
    public void Pages_are_served_as_html() =>
        Assert.StartsWith("text/html", verpixeld.WebApi.ExtensionWebFile.ContentType("setup.html"));
}
