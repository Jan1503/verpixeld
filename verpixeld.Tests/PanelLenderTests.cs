using Microsoft.Extensions.Logging.Abstractions;
using verpixeld.Orchestrator;

namespace verpixeld.Tests;

/// <summary>Who gets which panel when. Checked after every message: no panel ever has two masters.</summary>
public sealed class PanelLenderTests : IDisposable
{
    private const string A = "10.0.0.1", B = "10.0.0.2";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "panels-" + Guid.NewGuid().ToString("N"));
    private readonly Clock _clock = new();
    private readonly PanelStore _store;
    private readonly Walls _walls;
    private readonly PanelLender _lender;

    public PanelLenderTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Config"));
        _store = new PanelStore(new InstallPaths(_root));
        _walls = new Walls(_clock, "living", "hallway");
        _lender = new PanelLender(_store, _walls, _clock, NullLogger<PanelLender>.Instance);
        _store.Add(A, "living", sound: true);
        _store.Add(B, "hallway");
    }

    public void Dispose() => Directory.Delete(_root, true);

    private async Task Pass(double seconds)
    {
        for (var t = 0.0; t < seconds; t += 2)
        {
            _clock.Now += PanelLender.Every;
            await _lender.ApplyAsync();
        }
    }

    [Fact]
    public async Task A_panel_changes_its_wall_at_once_and_its_sound_stays()
    {
        await _lender.ApplyAsync();
        Assert.Equal("living", _walls.Control(A));
        Assert.Equal("hallway", _walls.Control(B));

        _store.Update(A, p => p with { Wall = "hallway" });
        await _lender.ApplyAsync();   // no time passes
        Assert.Equal("hallway", _walls.Control(A));
        Assert.Equal("hallway", _lender.ControlledBy(A));
        Assert.Equal("living", _walls.Sound(A));
    }

    [Fact]
    public async Task A_wall_that_does_not_confirm_keeps_the_panel_until_its_lease_is_over()
    {
        await _lender.ApplyAsync();
        _walls.Deaf.Add("living");
        _store.Update(A, p => p with { Wall = "hallway" });
        await _lender.ApplyAsync();
        Assert.Equal("living", _walls.Control(A));   // it may still be sending
        await Pass(4);
        Assert.Equal("living", _walls.Control(A));
        await Pass(4);
        Assert.Equal("hallway", _walls.Control(A));
    }

    [Fact]
    public async Task The_default_wall_stands_in_while_the_chosen_one_is_down()
    {
        await _lender.ApplyAsync();
        _walls.Stop("hallway");
        await Pass(10);
        Assert.Null(_walls.Control(B));   // a restart is no reason to show another wall
        await Pass(10);
        Assert.Equal("living", _walls.Control(B));
        Assert.Equal("hallway", _store.Find(B)!.Wall);   // the choice stays

        _walls.Start("hallway", _lender.ForStart("hallway"));
        await Pass(2);
        Assert.Equal("hallway", _walls.Control(B));
    }

    [Fact]
    public async Task A_wall_starts_with_its_panels()
    {
        await _lender.ApplyAsync();
        _walls.Stop("living");
        var first = _lender.ForStart("living");
        Assert.Equal(new WallPanel(A, true, true), Assert.Single(first.Panels));
        _walls.Start("living", first);
        Assert.Equal("living", _walls.Sound(A));
    }

    [Fact]
    public async Task A_panel_that_is_off_or_gone_belongs_to_nobody()
    {
        await _lender.ApplyAsync();
        _store.Update(A, p => p with { Enabled = false });
        _store.Remove(B);
        await _lender.ApplyAsync();
        Assert.Null(_walls.Control(A));
        Assert.Null(_walls.Sound(A));
        Assert.Null(_walls.Control(B));
    }

    [Fact]
    public async Task Panels_outlive_their_wall()
    {
        _store.Update(B, p => p with { SoundWall = "hallway" });
        await _lender.ApplyAsync();
        _walls.Remove("hallway");
        _store.Forget("hallway", "living");
        await _lender.ApplyAsync();
        Assert.Equal("living", _walls.Control(B));
        Assert.Null(_store.Find(B)!.SoundWall);
        Assert.Equal(_store.Current.Panels, new PanelStore(new InstallPaths(_root)).Current.Panels);   // saved
    }

    [Fact]
    public async Task Choosing_one_output_takes_the_sound_from_the_others()
    {
        _store.Update(B, p => p with { SoundWall = "living" });
        _store.PlayOnlyOn(B, "living");
        await _lender.ApplyAsync();
        Assert.Equal([B, A], _store.Current.Panels.Select(p => p.Host));   // the first one counts for volume
        Assert.Equal("living", _walls.Sound(B));
        Assert.Null(_walls.Sound(A));
        Assert.Equal("living", _walls.Control(A));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Walls that use a panel for as long as they are allowed to.</summary>
    private sealed class Walls(Clock clock, params string[] ids) : IPanelWalls
    {
        private readonly List<string> _ids = [.. ids];
        private readonly Dictionary<string, (WallPanels List, DateTimeOffset At)> _have = [];
        private readonly HashSet<string> _down = [];
        public readonly HashSet<string> Deaf = [];

        public IReadOnlyList<string> Ids => _ids;
        public string StateOf(string id) => _down.Contains(id) ? "stopped" : "running";
        public bool HasProcess(string id) => _ids.Contains(id) && !_down.Contains(id);

        public Task<bool> LendAsync(string id, WallPanels panels)
        {
            if (Deaf.Contains(id)) return Task.FromResult(false);
            _have[id] = (panels, clock.Now);
            foreach (var host in (string[])[A, B])
            {
                Assert.True(Users(host, p => p.Control).Count() <= 1, $"{host} is controlled twice");
                Assert.True(Users(host, p => p.Sound).Count() <= 1, $"{host} gets sound twice");
            }
            return Task.FromResult(true);
        }

        public void Stop(string id)
        {
            _down.Add(id);
            _have.Remove(id);
        }

        public void Start(string id, WallPanels first)
        {
            _down.Remove(id);
            _have[id] = (first, clock.Now);
        }

        public void Remove(string id)
        {
            _ids.Remove(id);
            _have.Remove(id);
        }

        public string? Control(string host) => Users(host, p => p.Control).SingleOrDefault();
        public string? Sound(string host) => Users(host, p => p.Sound).SingleOrDefault();

        private IEnumerable<string> Users(string host, Func<WallPanel, bool> use) => _have
            .Where(h => clock.Now - h.Value.At < WallPanels.Lease && h.Value.List.Panels.Any(p => p.Host == host && use(p)))
            .Select(h => h.Key);
    }
}
