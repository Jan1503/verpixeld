using verpixeld.MediaPlayer;

namespace verpixeld.Tests;

public class FfmpegLogTests
{
    private static readonly string Signed = "https://video.example.com/videoplayback/" + new string('a', 900) + "/error/seg.ts";

    [Fact]
    public void The_reconnect_of_every_segment_is_not_reported() =>
        Assert.Null(FfmpegLog.Line($"[in#0/hls @ 0x1] keepalive request failed for '{Signed}' with error: 'Invalid argument' when opening url, retrying with new connection"));

    [Fact]
    public void Trouble_is_reported_with_a_short_address()
    {
        var line = FfmpegLog.Line($"[in#0 @ 0x1] Error opening '{Signed}': Server returned 403 Forbidden");
        Assert.StartsWith("[in#0 @ 0x1] Error opening 'https://video.example.com/", line);
        Assert.EndsWith("…': Server returned 403 Forbidden", line);
        Assert.True(line!.Length < 200);
    }

    [Fact]
    public void The_banner_is_no_trouble() => Assert.Null(FfmpegLog.Line("  configuration: --enable-gpl --enable-libpulse"));

    [Fact]
    public void A_word_in_the_address_is_no_trouble() => Assert.Null(FfmpegLog.Line($"Opening '{Signed}' for reading"));
}
