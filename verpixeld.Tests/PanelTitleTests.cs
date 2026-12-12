using PixTone;
using verpixeld.MediaPlayer.Audio;
using Xunit;

namespace verpixeld.Tests;

public class PanelTitleTests
{
    [Theory]
    [InlineData("flv?port=1935&app=bcs&stream=channel0_main.bcs&user=viewer&password=secret123", "flv")]
    [InlineData("rtsp://admin:secret123@192.168.10.20:554/h264", "rtsp://192.168.10.20:554/h264")]
    [InlineData("stream.m3u8?token=abc", "stream.m3u8")]
    [InlineData("Radio Bob – Rock", "Radio Bob – Rock")]
    [InlineData("Beavis and Butt-Head (1993).S04E31.avi", "Beavis and Butt-Head (1993).S04E31.avi")]
    [InlineData("What? A song & more", "What? A song & more")]
    public void Credentials_never_reach_a_panel(string title, string expected)
    {
        var clean = PanelTitle.Clean(title);
        Assert.Equal(expected, clean);
        Assert.DoesNotContain("secret123", clean);
    }

    [Fact]
    public void Status_with_jpg_marks_a_jpeg_board()
    {
        Assert.True(AudioDiscovery.TryParseStatusJson(
            """{"kind":"verpixeld-audio","ip":"10.0.0.5","pic":7780,"jpg":1}""", "10.0.0.5", "http", out var linux));
        Assert.True(linux.Jpeg);
        Assert.True(AudioDiscovery.TryParseStatusJson(
            """{"kind":"verpixeld-audio","ip":"10.0.0.6","pic":7780}""", "10.0.0.6", "http", out var rp2350));
        Assert.False(rp2350.Jpeg);
    }

    [Fact]
    public void Status_wall_marks_a_panel_that_shows_the_live_wall()
    {
        Assert.True(AudioDiscovery.TryParseStatusJson(
            """{"kind":"verpixeld-audio","ip":"10.0.0.5","jpg":1,"wall":1}""", "10.0.0.5", "http", out var shows));
        Assert.True(shows.ShowsWall);
        Assert.True(AudioDiscovery.TryParseStatusJson(
            """{"kind":"verpixeld-audio","ip":"10.0.0.5","jpg":1}""", "10.0.0.5", "http", out var older));
        Assert.False(older.ShowsWall);
    }

    [Theory]
    [InlineData("Ferry Corsten", "Continuous Mix, Vol. 1", "Ferry Corsten - Continuous Mix, Vol. 1")]
    [InlineData("Ferry Corsten - Topic", "Out of the Blue", "Ferry Corsten - Out of the Blue")]
    [InlineData("Tiësto", "Tiësto - Live at the Great Pyramids", "Tiësto - Live at the Great Pyramids")]
    [InlineData("Armin van Buuren", "A State of Trance 1200 (Armin van Buuren)", "A State of Trance 1200 (Armin van Buuren)")]
    [InlineData("", "Song", "Song")]
    public void Artist_goes_in_front_once(string artist, string title, string expected) =>
        Assert.Equal(expected, PanelTitle.WithArtist(artist, title));

    [Theory]
    [InlineData("192.168.10.69", true)]
    [InlineData("192.168.30.6", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("172.17.0.1", false)]
    [InlineData("reterminal", false)]
    public void A_panel_follows_only_to_a_lan_address(string host, bool usable) =>
        Assert.Equal(usable, verpixeld.MediaPlayer.Audio.PixToneOutputService.IsUsable(host));

    [Fact]
    public void Status_screen_tells_a_speaker_from_a_panel()
    {
        Assert.True(AudioDiscovery.TryParseStatusJson(
            """{"kind":"verpixeld-audio","ip":"10.0.0.7","board":"esp32-speaker","screen":1}""", "10.0.0.7", "http",
            out var speaker));
        Assert.Equal(1, speaker.Screen);
        Assert.False(speaker.Redundant);
        Assert.True(AudioDiscovery.TryParseStatusJson(
            """{"kind":"verpixeld-audio","ip":"10.0.0.8","screen":1,"dup":1}""", "10.0.0.8", "http", out var wifi));
        Assert.True(wifi.Redundant);
        Assert.Equal(45, wifi.RedundantDelayMs);
        Assert.True(AudioDiscovery.TryParseStatusJson(
            """{"kind":"verpixeld-audio","ip":"10.0.0.9","dup":1,"dupms":90}""", "10.0.0.9", "http", out var later));
        Assert.Equal(90, later.RedundantDelayMs);
        Assert.True(AudioDiscovery.TryParseStatusJson(
            """{"kind":"verpixeld-audio","ip":"10.0.0.5","pic":7780,"jpg":1}""", "10.0.0.5", "http", out var panel));
        Assert.Equal(2, panel.Screen);
    }

    [Fact]
    public void Jpeg_chunks_carry_size_and_fit_a_datagram()
    {
        var file = new byte[3000];
        var chunks = PixToneProtocol.JpegChunks(1, 384, 192, file).ToList();
        Assert.Equal(3, chunks.Count);
        Assert.All(chunks, c => Assert.True(c.Length <= PixToneProtocol.JpegHeaderBytes + PixToneProtocol.JpegChunkBytes));
        Assert.Equal(384, BitConverter.ToUInt16(chunks[0], 8));
        Assert.Equal(3000u, BitConverter.ToUInt32(chunks[2], 12));
    }

    [Fact]
    public void Layout_list_carries_the_default_in_byte_10()
    {
        var with = PixToneProtocol.ListPackets(PanelList.Layouts, 1, ["A", "B", "C"], 0, 2).Single();
        var without = PixToneProtocol.ListPackets(PanelList.Layouts, 1, ["A", "B", "C"], 0).Single();
        Assert.Equal(2, with[10]);
        Assert.Equal(0xFF, without[10]);
    }
}

public class PublicAddressTests
{
    [Theory]
    [InlineData("https", "192.168.10.64:5006", "https://192.168.10.64:5006")]
    [InlineData("http", "verpixeld.local", "http://verpixeld.local")]
    [InlineData("http", "localhost:5000", null)]
    [InlineData("http", "127.0.0.1:5080", null)]
    [InlineData("http", "[::1]:5000", null)]
    [InlineData("http", "", null)]
    public void Only_lan_addresses_are_kept(string scheme, string host, string? expected) =>
        Assert.Equal(expected, verpixeld.Orchestrator.PublicAddress.FromRequest(scheme, host));

    [Fact]
    public void Api_packet_carries_the_address()
    {
        var p = PixToneProtocol.ApiPacket("https://192.168.10.64:5006");
        Assert.Equal(PixToneProtocol.MagicApi, BitConverter.ToUInt32(p, 0));
        Assert.Equal("https://192.168.10.64:5006", System.Text.Encoding.UTF8.GetString(p, 4, p.Length - 4));
    }
}
