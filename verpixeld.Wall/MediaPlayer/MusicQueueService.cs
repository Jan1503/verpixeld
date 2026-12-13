namespace verpixeld.MediaPlayer;

/// <summary>
///     One queue of songs (YouTube Music through the music search, or addresses of files) for every panel. It used to live in the
///     reTerminal's panel service; here the reTerminal, the P4 panel and the web UI share it. When a song the
///     queue started ends by itself (stopped near its end) the next one plays; Stop ends the queue run, and
///     Play after that stop starts the last queue song again.
/// </summary>
[LogTag("QUEUE")]
public sealed class MusicQueueService
{
    /// <param name="Sound">Always without a picture, also when songs play as video.</param>
    public sealed record Item(string Id, string Url, string Title, string Artist, string? Duration, bool Sound = false);

    private readonly MediaPlayerService _media;
    private readonly ILogger<MusicQueueService> _log;
    private readonly object _gate = new();
    private readonly List<Item> _items = [];
    private Item? _current;
    private Item? _resume;
    private DateTime _startedAt;
    private bool _sawPlaying;
    private PixTone.PlayState _last;
    private TimeSpan _lastPos, _lastDur;

    /// <summary>Raised when the queue changed (items, current song, video switch).</summary>
    public event Action? Changed;

    /// <summary>A note for the panels and the web UI, e.g. a song that could not be played.</summary>
    public string? Notice { get; private set; }

    public DateTime NoticeAt { get; private set; }

    /// <summary>Songs play as video on the wall (true) or as sound only. Read when a song starts.</summary>
    public bool Video { get; private set; }

    public MusicQueueService(MediaPlayerService media, ILogger<MusicQueueService> log)
    {
        _media = media;
        _log = log;
        _ = Task.Run(WatchLoop);
    }

    public Item? Current
    {
        get { lock (_gate) return _current; }
    }

    public int Count
    {
        get { lock (_gate) return _items.Count; }
    }

    private PixTone.PlayState State =>
        !_media.IsRunning ? PixTone.PlayState.Stopped
        : _media.IsPaused ? PixTone.PlayState.Paused : PixTone.PlayState.Playing;

    public object Snapshot()
    {
        lock (_gate)
            return new
            {
                // Something else plays and the queue waits for it (Next starts the queue).
                waiting = _current == null && _items.Count > 0 && State == PixTone.PlayState.Playing,
                video = Video,
                current = _current == null ? null : ItemJson(_current),
                items = _items.Select(ItemJson).ToArray(),
                notice = Notice,
                noticeAt = Notice == null ? (DateTime?)null : NoticeAt
            };
    }

    private static object ItemJson(Item i) => new
    {
        id = i.Id, url = i.Url, title = i.Title, artist = i.Artist, duration = i.Duration
    };

    /// <summary>Plays now (the queue stays), next (front) or last.</summary>
    public async Task AddAsync(Item item, string where)
    {
        if (where == "now")
        {
            await PlayAsync(item);
            return;
        }
        lock (_gate)
        {
            if (where == "next") _items.Insert(0, item);
            else _items.Add(item);
        }
        Changed?.Invoke();
        // Nothing playing (or only paused): start at once. While something else plays the song waits.
        bool idle;
        lock (_gate) idle = _current == null;
        if (State != PixTone.PlayState.Playing && idle) await PlayNextAsync();
    }

    public void Remove(int index)
    {
        lock (_gate)
            if (index >= 0 && index < _items.Count) _items.RemoveAt(index);
        Changed?.Invoke();
    }

    public void Clear()
    {
        lock (_gate) _items.Clear();
        Changed?.Invoke();
    }

    /// <summary>Video on the wall or sound only; a queue song that plays now switches at the same spot.</summary>
    public async Task SetVideoAsync(bool on)
    {
        if (on == Video) return;
        Video = on;
        Changed?.Invoke();
        Item? current;
        lock (_gate) current = _current;
        if (current == null || State != PixTone.PlayState.Playing) return;
        var at = _media.VideoPosition;
        await PlayAsync(current);
        if (at < TimeSpan.FromSeconds(5)) return;
        for (var i = 0; i < 40 && State != PixTone.PlayState.Playing; i++) await Task.Delay(250);
        await Task.Delay(1500);
        await _media.SeekAsync(at);
    }

    /// <summary>The panel's Next: true when the queue took it (it holds songs).</summary>
    public bool TryNext()
    {
        lock (_gate)
            if (_items.Count == 0) return false;
        _ = Task.Run(PlayNextAsync);
        return true;
    }

    /// <summary>The panel's Play while stopped: true when the queue starts its last song again.</summary>
    public bool TryResume()
    {
        Item? again;
        lock (_gate) again = _resume;
        if (again == null || State != PixTone.PlayState.Stopped) return false;
        _ = Task.Run(() => PlayAsync(again));
        return true;
    }

    /// <summary>Stop on a panel or in the web UI ends the queue run (the songs stay).</summary>
    public void Stopped()
    {
        lock (_gate) _current = null;
        Changed?.Invoke();
    }

    public Task SkipAsync() => PlayNextAsync();

    private async Task PlayNextAsync()
    {
        Item? next;
        lock (_gate)
        {
            next = _items.FirstOrDefault();
            if (next != null) _items.RemoveAt(0);
        }
        if (next == null)
        {
            Stopped();
            return;
        }
        await PlayAsync(next);
    }

    private async Task PlayAsync(Item item)
    {
        lock (_gate)
        {
            _current = item;
            _resume = item;
            _startedAt = DateTime.UtcNow;
            _sawPlaying = false;
        }
        Changed?.Invoke();
        bool ok;
        string? why = null;
        try
        {
            ok = await StartAsync(item);
            if (!ok) why = _media.LastPlaybackError ?? "playback failed";
        }
        catch (Exception ex)
        {
            ok = false;
            why = ex.Message;
        }
        if (ok) return;
        _log.LogWarning("{Title} did not start: {Message}", item.Title, why);
        Notice = $"{item.Title} could not be played: {why}";
        NoticeAt = DateTime.UtcNow;
        bool more;
        lock (_gate)
        {
            _current = null;
            more = _items.Count > 0;
        }
        Changed?.Invoke();
        if (more)
        {
            await Task.Delay(1500);
            await PlayNextAsync();
        }
    }

    private async Task<bool> StartAsync(Item item)
    {
        var sound = item.Sound || !Video;
        if (YouTubeService.IsYouTubeUrl(item.Url))
        {
            _media.NextBoardTitle = Audio.PanelTitle.WithArtist(item.Artist, item.Title);
            return await _media.PlayYouTubeVideoAsync(item.Url, false, sound);
        }
        var name = item.Title.Replace('/', '-').Replace('\\', '-');
        _media.LastPlaybackError = null;
        if (sound) await _media.PlayNetworkAudioAsync(item.Url, "Stream", name);
        else await _media.PlayNetworkVideoAsync(item.Url, "Stream", name, new Uri(item.Url).Scheme, false);
        return _media.IsRunning || _media.LastPlaybackError == null;
    }

    /// <summary>Watches the player: a queue song that stopped by itself near its end moves the queue on.</summary>
    private async Task WatchLoop()
    {
        while (true)
        {
            try
            {
                await Task.Delay(500);
                Watch();
            }
            catch (Exception ex)
            {
                _log.LogDebug("watch: {Message}", ex.Message);
            }
        }
    }

    private void Watch()
    {
        var state = State;
        var prev = _last;
        _last = state;
        Item? current;
        lock (_gate)
        {
            current = _current;
            if (current != null && state == PixTone.PlayState.Playing) _sawPlaying = true;
            // Something else plays (radio, a film): Play after a stop belongs to the player again.
            if (current == null && state == PixTone.PlayState.Playing) _resume = null;
            if (state == PixTone.PlayState.Playing)
            {
                _lastPos = _media.VideoPosition;
                _lastDur = _media.VideoDuration;
            }
        }
        if (current == null || state != PixTone.PlayState.Stopped || prev == PixTone.PlayState.Stopped) return;
        // Starting a song passes through "stopped"; only count a stop after it played for a while.
        if (!_sawPlaying || DateTime.UtcNow - _startedAt < TimeSpan.FromSeconds(8)) return;
        // Stopped in the middle (by hand somewhere): the queue waits.
        if (_lastDur > TimeSpan.Zero && _lastPos + TimeSpan.FromSeconds(6) < _lastDur)
        {
            Stopped();
            return;
        }
        _ = Task.Run(PlayNextAsync);
    }
}
