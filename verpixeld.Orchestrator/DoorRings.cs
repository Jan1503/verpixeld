using System.Globalization;

namespace verpixeld.Orchestrator;

/// <summary>
///     The door's ring history for the panels: one camera picture per real ring, kept for <see cref="Keep" />.
///     A picture is a file named by the ring's Unix time (<c>1798000000.jpg</c>), so the list is the folder.
/// </summary>
public sealed class DoorRings
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    /// <summary>At most this many rings are listed (newest first); older ones stay until <see cref="Keep" />.</summary>
    public const int MaxListed = 100;

    private readonly string _dir;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();

    public DoorRings(string dir, Func<DateTimeOffset>? now = null)
    {
        _dir = dir;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Keeps a ring's picture (a JPEG) and drops those past <see cref="Keep" />.</summary>
    public void Save(DateTimeOffset at, byte[] jpeg)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(_dir);
            var file = PathOf(at.ToUnixTimeSeconds());
            var tmp = file + ".tmp";
            File.WriteAllBytes(tmp, jpeg);
            File.Move(tmp, file, true);
            PruneLocked();
        }
    }

    /// <summary>The rings with a picture, newest first (Unix seconds), at most <see cref="MaxListed" />.</summary>
    public IReadOnlyList<long> List()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_dir)) return [];
            var oldest = (_now() - Keep).ToUnixTimeSeconds();
            return Times().Where(t => t >= oldest).OrderByDescending(t => t).Take(MaxListed).ToList();
        }
    }

    /// <summary>A ring's picture, or null.</summary>
    public byte[]? Read(long at)
    {
        lock (_gate)
        {
            var file = PathOf(at);
            return File.Exists(file) ? File.ReadAllBytes(file) : null;
        }
    }

    /// <summary>Drops the pictures past <see cref="Keep" /> (and half-written ones).</summary>
    public void Prune()
    {
        lock (_gate) PruneLocked();
    }

    private void PruneLocked()
    {
        if (!Directory.Exists(_dir)) return;
        var oldest = (_now() - Keep).ToUnixTimeSeconds();
        foreach (var f in Directory.EnumerateFiles(_dir))
        {
            var name = Path.GetFileName(f);
            var old = name.EndsWith(".tmp", StringComparison.Ordinal) ||
                      (TimeOf(name) is { } t && t < oldest);
            if (!old) continue;
            try { File.Delete(f); }
            catch (IOException) { }
        }
    }

    private IEnumerable<long> Times() =>
        Directory.EnumerateFiles(_dir, "*.jpg").Select(f => TimeOf(Path.GetFileName(f))).OfType<long>();

    private static long? TimeOf(string name) =>
        name.EndsWith(".jpg", StringComparison.Ordinal) &&
        long.TryParse(name.AsSpan(0, name.Length - 4), NumberStyles.None, CultureInfo.InvariantCulture, out var t)
            ? t
            : null;

    // a number only: no other path can come from a request
    private string PathOf(long at) => Path.Combine(_dir, at.ToString(CultureInfo.InvariantCulture) + ".jpg");

    /// <summary>How a panel shows a ring's time: Berlin time, e.g. "Sat 2 Jan, 14:05".</summary>
    public static string Label(long at)
    {
        var utc = DateTimeOffset.FromUnixTimeSeconds(at).UtcDateTime;
        DateTime local;
        try { local = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin")); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { local = utc.ToLocalTime(); }
        return local.ToString("ddd d MMM, HH:mm", CultureInfo.InvariantCulture);
    }
}
