using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using verpixeld.MediaPlayer;
using verpixeld.MediaPlayer.Audio;
using verpixeld.Tests.Endpoints;

namespace verpixeld.Tests;

/// <summary>Announcements over what plays, and the alarm switch.</summary>
[Collection(HostCollection.Name)]
public sealed class AnnouncementTests(HostFixture host)
{
    private static readonly int Fade = AnnouncementService.FadeFrames;

    // One of its own: the mixer of the host ends the messages of its one, because no panel is there.
    private AnnouncementService Announcements { get; } =
        new(host.Services.GetRequiredService<PixToneOutputService>(), NullLogger<AnnouncementService>.Instance);

    /// <summary>Left channel of what the panels get while the program below is a constant.</summary>
    private short[] Send(int frames, short below)
    {
        var sound = new short[frames * 2];
        Array.Fill(sound, below);
        Announcements.Mix(MemoryMarshal.AsBytes(sound.AsSpan()));
        return sound.Where((_, i) => i % 2 == 0).ToArray();
    }

    private static short[] Message(int frames, short value)
    {
        var pcm = new short[frames * 2];
        Array.Fill(pcm, value);
        return pcm;
    }

    [Fact]
    public void The_sound_below_gets_quiet_and_is_loud_again()
    {
        Assert.All(Send(360, 1000), s => Assert.Equal(1000, s));
        Announcements.Enqueue(Message(4800, 5000), null);
        Assert.True(Announcements.Active);

        var lead = Send(Fade, 1000);
        Assert.InRange(lead[0], 990, 1000);
        Assert.InRange(lead[^1], 115, 125);
        Assert.All(Send(4800, 1000)[..^1], s => Assert.InRange(s, 5115, 5125));
        Assert.False(Announcements.Active);

        var after = Send(Fade, 1000);
        Assert.InRange(after[0], 115, 125);
        Assert.All(Send(360, 1000), s => Assert.Equal(1000, s));
    }

    [Fact]
    public void Messages_wait_for_each_other_and_can_be_ended()
    {
        Announcements.Enqueue(Message(100, 5000), null);
        Announcements.Enqueue(Message(100, 7000), null);
        var heard = Send(2 * Fade + 200, 0);
        Assert.Equal((5000, 0, 7000), (heard[Fade + 50], heard[Fade + 150], heard[2 * Fade + 150]));

        Announcements.Enqueue(Message(48000, 5000), null);
        Announcements.Enqueue(Message(48000, 5000), null);
        Announcements.Stop();
        Assert.False(Announcements.Active);
        Assert.All(Send(Fade, 0), s => Assert.Equal(0, s));
    }

    [Fact]
    public void Nothing_gets_louder_than_possible()
    {
        Announcements.Enqueue(Message(360, short.MaxValue), null);
        Assert.Equal(short.MaxValue, Send(Fade + 300, short.MaxValue)[^1]);
        Send(2 * Fade, 0);
    }

    [Fact]
    public async Task The_volume_is_back_afterwards_unless_somebody_turned_it()
    {
        var board = host.Services.GetRequiredService<PixToneOutputService>();
        board.SetVolume(20, true);
        Announcements.Enqueue(Message(100, 1), 60);
        await Until(() => board is { Volume: 60, Muted: false });
        Send(Fade + 200, 0);
        await Until(() => board is { Volume: 20, Muted: true });

        board.SetVolume(20, false);
        Announcements.Enqueue(Message(100, 1), 60);
        await Until(() => board.Volume == 60);
        board.SetVolume(35);
        Send(Fade + 200, 0);
        await Task.Delay(200);
        Assert.Equal(35, board.Volume);
    }

    [Fact]
    public async Task Without_an_audio_panel_it_says_so()
    {
        var answer = await host.PostJson("/api/announce", new { url = "http://sound.test/a.mp3" });
        Assert.False(answer.Success());
        Assert.Contains("audio panel", answer.ToString());
        Assert.False((await host.PostJson("/api/announce", new { url = "/etc/passwd" })).Success());
    }

    [Fact]
    public async Task Alarms_are_switched_together()
    {
        var alarms = host.Services.GetRequiredService<AlarmService>();
        foreach (var old in alarms.Alarms) alarms.Remove(old.Id);
        var on = alarms.Save(new AlarmEntry { Hour = 6, Label = "Work" });
        alarms.Save(new AlarmEntry { Hour = 9, Enabled = false });

        var state = (await host.GetJson("/api/state")).GetProperty("data").GetProperty("alarm");
        Assert.True(state.GetProperty("on").GetBoolean());
        Assert.Equal("Work", state.Str("label"));
        Assert.InRange(state.GetProperty("next").GetDateTime(), DateTime.UtcNow, DateTime.UtcNow.AddDays(4));

        await host.PostJson("/api/alarms/enabled?on=false");
        Assert.DoesNotContain(alarms.Alarms, a => a.Enabled);
        Assert.Null(alarms.NextAny());
        await host.PostJson("/api/alarms/enabled?on=true");
        Assert.Equal(on.Id, Assert.Single(alarms.Alarms, a => a.Enabled).Id);
        foreach (var old in alarms.Alarms) alarms.Remove(old.Id);
    }

    [Fact]
    public void Alarm_times_are_those_of_the_clock_on_the_wall()
    {
        Assert.Equal(new DateTime(2026, 1, 5, 6, 0, 0), AlarmService.ToUtc(new DateTime(2026, 1, 5, 7, 0, 0)));
        Assert.Equal(new DateTime(2026, 7, 6, 5, 0, 0), AlarmService.ToUtc(new DateTime(2026, 7, 6, 7, 0, 0)));
        Assert.Equal(new DateTime(2026, 3, 29, 1, 30, 0), AlarmService.ToUtc(new DateTime(2026, 3, 29, 2, 30, 0)));
    }

    private static async Task Until(Func<bool> met)
    {
        for (var i = 0; i < 100 && !met(); i++) await Task.Delay(50);
        Assert.True(met());
    }
}
