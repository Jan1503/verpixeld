using CanvasManagement;
using CanvasManagement.Interfaces;
using verpixeld.Hardware;
using verpixeld.Interfaces;
using verpixeld.Layout;
using verpixeld.MediaPlayer;
using verpixeld.MediaPlayer.Audio;

namespace verpixeld.Services;

/// <summary>Everything a remote control needs to know about a wall, in one piece.</summary>
/// <param name="Layout">The saved layout on display; null when what is on display was never saved.</param>
/// <param name="Lists">Changes when a layout, a dashboard, a favorite, a station or a remembered song does; then read them again.</param>
public sealed record WallState(
    WallState.LightState Light, string? Layout, IReadOnlyList<WallState.Content> Contents, Show? Show, WallState.MediaState Media,
    DateTime? SleepUntil, WallState.AlarmState Alarm, WallState.SpectrumState Spectrum, string Lists)
{
    /// <param name="Brightness">In percent; keeps its value while the wall is off.</param>
    /// <param name="NightMode">The schedule for the night runs.</param>
    /// <param name="NightActive">It is night for that schedule.</param>
    public sealed record LightState(bool On, int Brightness, bool NightMode, bool NightActive);

    /// <param name="Settings">Goes up when a setting of the extension changes; read them under /api/canvas/{name}/extension.</param>
    public sealed record Content(string Canvas, string Extension, int Settings);

    public sealed record Station(string Id, string Name);

    /// <param name="State">idle, playing or paused.</param>
    /// <param name="Audio">Sound without a picture.</param>
    /// <param name="Station">Set while the radio plays a saved station.</param>
    /// <param name="Title">The song on the radio, the name in the tags or that of the file.</param>
    /// <param name="Duration">In seconds; null for what has no end.</param>
    /// <param name="Position">In seconds, at the time <paramref name="PositionAt" />.</param>
    /// <param name="Picture">Changes with the picture under /api/media/current-thumbnail.</param>
    /// <param name="Shuffle">For the files of a folder, like <paramref name="Repeat" />.</param>
    /// <param name="Queued">Songs that wait in the queue.</param>
    /// <param name="Announces">Messages can be heard over what plays, because an audio panel plays the sound.</param>
    public sealed record MediaState(
        string State, bool Audio, bool Radio, Station? Station, string? Title, string? Artist, string? Album,
        double? Duration, double? Position, DateTime? PositionAt, bool Seekable, int Volume, bool Muted, string? Picture,
        bool Shuffle = false, bool Repeat = false, int Queued = 0, bool Announces = false);

    /// <param name="On">At least one alarm is on.</param>
    /// <param name="Next">When the next one rings.</param>
    /// <param name="Ringing">The volume still climbs.</param>
    /// <param name="RangAt">When one rang the last time, since the start of the wall.</param>
    public sealed record AlarmState(bool On, DateTime? Next, string? Label, bool Ringing, DateTime? RangAt, string? RangLabel);

    /// <param name="Available">An audio panel sends the levels.</param>
    public sealed record SpectrumState(bool Available, bool On);
}

/// <summary>Puts <see cref="WallState" /> together. Cheap enough to be asked several times a second.</summary>
public sealed class WallStateService(
    CanvasManager canvases, INightModeManager night, ILayoutLoaderService loader, LayoutStorageManager layouts,
    ICanvasContentManager contents, ShowService shows, MediaPlayerService media, PixToneOutputService board,
    RadioService radio, SleepTimerService sleep, FavoritesService favorites, SongLogService songs,
    AlarmService alarms, MusicQueueService queue, IAudioVisualizerService spectrum)
{
    public WallState Read()
    {
        var (on, brightness, schedule) = Light(canvases, night);
        return new WallState(
            new WallState.LightState(on, brightness, schedule, schedule && night.GetStatus().isActive),
            loader.CurrentLayoutName,
            contents.GetAllContents().Where(c => c.CanvasName != ShowService.CanvasName)
                .OrderBy(c => c.CanvasName, StringComparer.Ordinal)
                .Select(c => new WallState.Content(c.CanvasName, c.ExtensionDisplayName, c.Settings.Revision)).ToList(),
            shows.Current,
            Media() with { Shuffle = media.ShuffleMode, Repeat = media.RepeatMode, Queued = queue.Count, Announces = board.IsSelected },
            sleep.Until?.ToUniversalTime(),
            Alarm(),
            new WallState.SpectrumState(spectrum.IsRunning || spectrum.ExternalAvailable?.Invoke() == true, spectrum.IsRunning),
            Lists());
    }

    /// <summary>Switched on or not, the level in percent (kept while off), and whether the schedule runs.</summary>
    public static (bool On, int Brightness, bool Schedule) Light(CanvasManager canvases, INightModeManager night)
    {
        var on = canvases.Brightness > 0.005f;
        var level = on ? canvases.Brightness : night.OwnBrightness;
        return (on, Math.Clamp((int)Math.Round(level * 100), 1, 100), night.GetConfiguration().Enabled);
    }

    private WallState.AlarmState Alarm()
    {
        var next = alarms.Next();
        return new WallState.AlarmState(alarms.Alarms.Any(a => a.Enabled), next is { } n ? AlarmService.ToUtc(n.At) : null,
            FirstText(next?.Alarm.Label), alarms.Ringing != null, alarms.Rang?.At, FirstText(alarms.Rang?.Alarm.Label));
    }

    private WallState.MediaState Media()
    {
        var volume = board.IsSelected ? board.Volume : (int)Math.Round(media.Volume * 100);
        var muted = board.IsSelected ? board.Muted : media.IsMuted;
        if (!media.IsRunning)
            return new WallState.MediaState("idle", false, false, null, null, null, null, null, null, null, false, volume, muted, null);

        var state = media.IsPaused ? "paused" : "playing";
        if (media.IsRadioPlaying)
        {
            var now = radio.Now;
            var station = now.Station is { } s ? new WallState.Station(s.Id, s.Name) : null;
            var name = station?.Name ?? media.RadioStationName;
            var onAir = string.IsNullOrWhiteSpace(now.StreamTitle) ? null : now.StreamTitle;
            return new WallState.MediaState(state, true, true, station, onAir ?? name, onAir == null ? null : name, null,
                null, null, null, false, volume, muted, $"{name}|{onAir}");
        }

        var tags = media.Metadata;
        var song = queue.Current;
        var title = FirstText(song?.Title, tags?.Title, media.CurrentYouTubeInfo?.Title, FileName(media.CurrentAudio), FileName(media.CurrentVideo));
        double? duration = media.VideoDuration.TotalSeconds is > 0 and var d ? Math.Round(d, 1) : null;
        return new WallState.MediaState(state, media.IsAudioPlayback, false, null, title, FirstText(song?.Artist, tags?.Artist), FirstText(tags?.Album),
            duration, duration == null ? null : Math.Round(media.VideoPosition.TotalSeconds, 1), duration == null ? null : DateTime.UtcNow,
            duration != null && media.SeekingSupported, volume, muted, $"{title}|{media.CurrentVideo ?? media.CurrentAudio}");
    }

    /// <summary>A mark of everything that can be picked from a list.</summary>
    private string Lists()
    {
        var mark = new HashCode();
        mark.Add(layouts.Changed);
        foreach (var d in HomeAssistantBridge.Dashboards)
        {
            mark.Add(d);
            foreach (var v in HomeAssistantBridge.DashboardViews.GetValueOrDefault(d.Path, [])) mark.Add(v);
        }
        foreach (var f in favorites.Favorites) { mark.Add(f.Id); mark.Add(f.Name); }
        foreach (var s in radio.Stations) { mark.Add(s.Id); mark.Add(s.Name); }
        foreach (var s in songs.SavedSongs) { mark.Add(s.Title); mark.Add(s.Source); }
        return ((uint)mark.ToHashCode()).ToString("x8");
    }

    private static string? FirstText(params string?[] texts) => texts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));

    private static string? FileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var bare = path.Contains("://") ? path.Split('?')[0] : path;
        return bare[(bare.LastIndexOfAny(['/', '\\']) + 1)..];
    }
}
