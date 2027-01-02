using verpixeld.Orchestrator;
using Xunit;

namespace verpixeld.Tests;

public class DoorRingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vp-rings-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Lists_newest_first_and_reads_a_picture_back()
    {
        var rings = new DoorRings(_dir, () => _now);
        rings.Save(_now.AddHours(-2), [1, 2, 3]);
        rings.Save(_now.AddMinutes(-5), [4, 5]);

        Assert.Equal([_now.AddMinutes(-5).ToUnixTimeSeconds(), _now.AddHours(-2).ToUnixTimeSeconds()], rings.List());
        Assert.Equal([4, 5], rings.Read(_now.AddMinutes(-5).ToUnixTimeSeconds()));
        Assert.Null(rings.Read(42));
    }

    [Fact]
    public void Drops_rings_older_than_30_days_and_leftovers()
    {
        var rings = new DoorRings(_dir, () => _now);
        rings.Save(_now.AddDays(-10), [1]);
        File.WriteAllBytes(Path.Combine(_dir, "123.jpg.tmp"), [9]);
        File.WriteAllBytes(Path.Combine(_dir, "notes.txt"), [9]);
        _now = _now.AddDays(25);
        rings.Save(_now, [2]);

        Assert.Equal([_now.ToUnixTimeSeconds()], rings.List());
        Assert.False(File.Exists(Path.Combine(_dir, "123.jpg.tmp")));
        Assert.True(File.Exists(Path.Combine(_dir, "notes.txt")));
    }

    [Fact]
    public void Nothing_saved_is_an_empty_list() => Assert.Empty(new DoorRings(_dir, () => _now).List());

    [Fact]
    public void Label_is_berlin_time() =>
        // 2027-01-02 13:05 UTC is 14:05 in Berlin (winter time)
        Assert.Equal("Sat 2 Jan, 14:05", DoorRings.Label(new DateTimeOffset(2027, 1, 2, 13, 5, 0, TimeSpan.Zero).ToUnixTimeSeconds()));
}
