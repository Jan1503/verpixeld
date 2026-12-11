using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using PixPlane;
using PixTone;
using verpixeld.Configuration;
using verpixeld.Services;
using verpixeld.Walls;

namespace verpixeld.Tests;

public class ReceiverDevicesTests
{
    private const string Status =
        """{"kind":"verpixeld-panel","board":"pi","ip":"10.0.0.5","name":"Hallway","host":"pi4","ver":"1.1","w":384,"h":192,"bits":24,"udp":7777,"web":5000,"up":7,"camera":1,"cameraName":"Cam 510","audio":{"udp":7779,"screen":0,"vol":35,"mute":1,"lat":65}}""";

    [Fact]
    public void A_receiver_is_a_panel_and_an_audio_board()
    {
        Assert.True(PanelDiscovery.TryParseStatusJson(Status, "10.0.0.5", "http", out var panel));
        Assert.Equal((7777, true, "Cam 510"), (panel.UdpPort, panel.Rgb, panel.Camera));
        Assert.True(AudioDiscovery.TryParseStatusJson(Status, "10.0.0.5", "http", out var board));
        Assert.Equal((7779, 35, true, 65, 0, "Hallway", 7),
            (board.UdpPort, board.Volume, board.Muted, board.LatencyMs, board.Screen, board.Name, board.Uptime));
    }

    [Fact]
    public void Without_a_sound_card_or_with_the_camera_off_it_is_only_a_panel()
    {
        const string plain = """{"kind":"verpixeld-panel","ip":"10.0.0.5","bits":24,"camera":0,"cameraName":"Cam 510"}""";
        Assert.False(AudioDiscovery.TryParseStatusJson(plain, "10.0.0.5", "http", out _));
        Assert.True(PanelDiscovery.TryParseStatusJson(plain, "10.0.0.5", "http", out var panel));
        Assert.Equal("", panel.Camera);
    }

    [Fact]
    public void Camera_input()
    {
        Assert.Equal("-f v4l2 -input_format mjpeg -framerate 15 -video_size 640x480 -i /dev/video0 ",
            LocalCameraService.InputArgs("/dev/video0", "mjpeg", 15, "640x480"));
        Assert.EndsWith("-i \"http://10.0.0.5:5000/camera?w=1280&h=720&fps=20\" ",
            LocalCameraService.InputArgs("http://10.0.0.5:5000/camera", "mjpeg", 20, "1280x720"));
        // nothing gets out of the quotes
        Assert.Equal(2, LocalCameraService.InputArgs("http://10.0.0.5/a\" -y /etc/x", "mjpeg", 20, "640x480").Count(c => c == '"'));
    }

    [Fact]
    public void A_new_wall_with_a_sound_card_plays_there()
    {
        var main = new ConfigurationBuilder().Build();
        var panel = new NetworkPanelTarget { Host = "10.0.0.5", Width = 384, Height = 192, Rgb = true };
        var sound = WallStore.InitialSettings(main, panel, true)["PixTone"]!;
        var board = Assert.Single(sound["Panels"]!.AsArray())!;
        Assert.Equal(("10.0.0.5", true), ((string?)board["Host"], (bool)board["Audio"]!));
        Assert.Null(WallStore.InitialSettings(main, panel)["PixTone"]!["Panels"]);
    }
}
