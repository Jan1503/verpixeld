namespace verpixeld.Orchestrator;

/// <summary>What the lender needs to know about the walls; <see cref="WallProcesses" /> in the program.</summary>
public interface IPanelWalls
{
    /// <summary>All walls, the default one first.</summary>
    IReadOnlyList<string> Ids { get; }

    /// <summary>starting, running, silent, stopped or failing.</summary>
    string StateOf(string id);

    /// <summary>The wall has a process that may be talking to panels.</summary>
    bool HasProcess(string id);

    /// <summary>True when the wall has confirmed the list.</summary>
    Task<bool> LendAsync(string id, WallPanels panels);
}

/// <summary>
///     Lends the panels to the walls. A panel is never controlled, or given sound, by two walls: it is taken from
///     the old one first, and goes to the new one when that has confirmed it or its lease has run out. If the wall
///     a panel shows is down for a while, the default wall stands in until it is back.
/// </summary>
[LogTag("PANELS")]
public sealed class PanelLender(PanelStore store, IPanelWalls walls, TimeProvider time, ILogger<PanelLender> log)
{
    internal static readonly TimeSpan Every = TimeSpan.FromSeconds(2);
    internal static readonly TimeSpan StandInAfter = TimeSpan.FromSeconds(15);

    // Longer than the wall's own count, which starts when the list arrives.
    private static readonly TimeSpan Lease = WallPanels.Lease + TimeSpan.FromSeconds(1);

    private readonly record struct Use(string Host, bool Sound);

    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Dictionary<Use, (string Wall, DateTimeOffset Until)> _held = [];
    private readonly Dictionary<string, DateTimeOffset> _lastUp = [];

    /// <summary>The wall that controls the panel now, or null.</summary>
    public string? ControlledBy(string host)
    {
        lock (_gate) return _held.TryGetValue(new Use(host, false), out var h) ? h.Wall : null;
    }

    /// <summary>For a wall that starts: what it can have at once. Its former process is gone.</summary>
    public WallPanels ForStart(string id)
    {
        lock (_gate) return Grant(id, time.GetUtcNow());
    }

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await ApplyAsync().ConfigureAwait(false);
                await Task.Delay(Every, time, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                log.LogWarning("{Message}", e.Message);
            }
        }
    }

    /// <summary>Tells every wall its panels, and once more when that has freed one another wall waits for.</summary>
    public async Task ApplyAsync()
    {
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            for (var round = 0; round < 3; round++)
            {
                List<(string Id, WallPanels List)> messages;
                lock (_gate)
                {
                    var now = time.GetUtcNow();
                    foreach (var id in walls.Ids)
                        if (walls.StateOf(id) is "starting" or "running" || !_lastUp.ContainsKey(id)) _lastUp[id] = now;
                    messages = [.. walls.Ids.Where(walls.HasProcess).Select(id => (id, Grant(id, now)))];
                }
                var confirmed = await Task.WhenAll(messages.Select(m => walls.LendAsync(m.Id, m.List))).ConfigureAwait(false);
                var freed = false;
                lock (_gate)
                    foreach (var ((id, list), yes) in messages.Zip(confirmed))
                        if (yes)
                            foreach (var use in _held.Where(h => h.Value.Wall == id && !Has(list, h.Key)).Select(h => h.Key).ToList())
                                freed |= _held.Remove(use);
                if (!freed) return;
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    private static bool Has(WallPanels list, Use use) =>
        list.Panels.Any(p => p.Host == use.Host && (use.Sound ? p.Sound : p.Control));

    private WallPanels Grant(string id, DateTimeOffset now)
    {
        var current = store.Current;
        List<WallPanel> list = [];
        foreach (var p in current.Panels.Where(p => p.Enabled))
        {
            var control = ShownWall(p, now) == id && Take(new Use(p.Host, false), id, now);
            var sound = p.SoundWall == id && Take(new Use(p.Host, true), id, now);
            if (control || sound) list.Add(new WallPanel(p.Host, control, sound, p.PreviewWidth, p.FollowsWall));
        }
        return new WallPanels(list, current.Picture);
    }

    private string? ShownWall(Panel p, DateTimeOffset now)
    {
        var ids = walls.Ids;
        return ids.Contains(p.Wall) && IsUp(p.Wall) ? p.Wall : ids.FirstOrDefault();

        bool IsUp(string id) => !_lastUp.TryGetValue(id, out var at) || now - at < StandInAfter;
    }

    private bool Take(Use use, string id, DateTimeOffset now)
    {
        if (_held.TryGetValue(use, out var held) && held.Wall != id && now < held.Until && walls.HasProcess(held.Wall)) return false;
        _held[use] = (id, now + Lease);
        return true;
    }
}
