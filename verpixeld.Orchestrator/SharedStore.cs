using System.Text.Json;

namespace verpixeld.Orchestrator;

/// <summary>
///     What all walls have in common (Config/shared.json): access to Home Assistant and the AI services, network
///     shares and radio stations. The only place that saves them.
/// </summary>
public sealed class SharedStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _file;
    private readonly SharePasswords _passwords;
    private readonly Lock _gate = new();
    private volatile SharedSettings _current;

    public SharedStore(InstallPaths paths)
    {
        _file = FileIn(paths);
        _passwords = SharePasswords.OpenOrCreate(Path.Combine(paths.Config, ".share_key"));
        _current = File.Exists(_file) ? Read() : SharedSettings.Empty;
    }

    internal static string FileIn(InstallPaths paths) => Path.Combine(paths.Config, "shared.json");

    public SharedSettings Current => _current;

    /// <summary><see cref="Current" /> is another one now.</summary>
    public event Action? Changed;

    public void SetHomeAssistant(HaAccess access) => Change(s => s with { HomeAssistant = access });

    public void SetAi(Func<AiAccess, AiAccess> change) => Change(s => s with { Ai = change(s.Ai) });

    // ---- network shares -----------------------------------------------------------------

    public NetworkShare AddShare(string name, string server, string path, string? domain, string? username, string? password)
    {
        var share = new NetworkShare(Guid.NewGuid().ToString("N")[..8], name, server, path, domain, username,
            password, false, DateTime.UtcNow);
        Change(s => s with { Shares = [.. s.Shares, share = share with { IsDefault = s.Shares.Count == 0 }] });
        return share;
    }

    /// <summary>Null when there is no such share.</summary>
    public NetworkShare? UpdateShare(string id, Func<NetworkShare, NetworkShare> change)
    {
        NetworkShare? changed = null;
        Change(s =>
        {
            if (s.Shares.FirstOrDefault(x => x.Id == id) is not { } share) return s;
            changed = change(share);
            var takesDefault = changed.IsDefault && !share.IsDefault;
            return s with
            {
                Shares = [.. s.Shares.Select(x => x.Id == id ? changed : takesDefault ? x with { IsDefault = false } : x)]
            };
        });
        return changed;
    }

    public bool RemoveShare(string id) =>
        Change(s => s.Shares.Any(x => x.Id == id) ? s with { Shares = [.. s.Shares.Where(x => x.Id != id)] } : s);

    // ---- radio stations -----------------------------------------------------------------

    /// <summary>Adds a station, or returns the saved one with the same stream or Radio Browser id.</summary>
    public SavedStation AddStation(SavedStation station)
    {
        if (string.IsNullOrWhiteSpace(station.Name)) throw new ArgumentException("Station name required");
        RefuseOtherThanStream(station.Url);
        Change(s =>
        {
            if (s.Stations.FirstOrDefault(x => x.IsSameAs(station.StationUuid, station.Url)) is { } existing)
            {
                station = existing;
                return s;
            }
            station = AsNew(station, s.Stations) with { AddedAt = DateTime.UtcNow };
            return s with { Stations = [.. s.Stations, station] };
        });
        return station;
    }

    /// <summary>An empty name or address keeps the old one; icon and tags can be emptied, only null keeps them.</summary>
    public bool UpdateStation(string id, string? name, string? url, string? favicon, string? tags)
    {
        if (!string.IsNullOrWhiteSpace(url)) RefuseOtherThanStream(url);
        var found = false;
        Change(s => s with
        {
            Stations = [.. s.Stations.Select(x =>
            {
                if (x.Id != id) return x;
                found = true;
                return x with
                {
                    Name = string.IsNullOrWhiteSpace(name) ? x.Name : name.Trim(),
                    Url = string.IsNullOrWhiteSpace(url) ? x.Url : url.Trim(),
                    Favicon = favicon?.Trim() ?? x.Favicon,
                    Tags = tags?.Trim() ?? x.Tags
                };
            })]
        });
        return found;
    }

    public bool RemoveStation(string id) =>
        Change(s => s.Stations.Any(x => x.Id == id) ? s with { Stations = [.. s.Stations.Where(x => x.Id != id)] } : s);

    /// <summary>Moves a station up (negative) or down (positive) in the list.</summary>
    public bool MoveStation(string id, int delta)
    {
        var found = false;
        Change(s =>
        {
            var list = s.Stations.ToList();
            var from = list.FindIndex(x => x.Id == id);
            found = from >= 0;
            var to = found ? (int)Math.Clamp((long)from + delta, 0, list.Count - 1) : from;
            if (to == from) return s;
            var station = list[from];
            list.RemoveAt(from);
            list.Insert(to, station);
            return s with { Stations = list };
        });
        return found;
    }

    /// <summary>Puts the stations in the given order; those not named stay at the end.</summary>
    public void OrderStations(IReadOnlyList<string> ids) => Change(s =>
    {
        var first = ids.Distinct().Select(id => s.Stations.FirstOrDefault(x => x.Id == id)).OfType<SavedStation>().ToList();
        return s with { Stations = [.. first, .. s.Stations.Where(x => !first.Contains(x))] };
    });

    /// <summary>Adds stations from an export. Returns how many were new.</summary>
    public int ImportStations(IEnumerable<SavedStation> stations, bool replace)
    {
        var added = 0;
        Change(s =>
        {
            var list = replace ? [] : s.Stations.ToList();
            added = AddMissing(list, stations);
            return s with { Stations = list };
        });
        return added;
    }

    internal static int AddMissing(List<SavedStation> list, IEnumerable<SavedStation> stations)
    {
        var added = 0;
        foreach (var station in stations)
        {
            if (string.IsNullOrWhiteSpace(station.Name) || !SavedStation.IsStream(station.Url)) continue;
            if (list.Exists(x => x.IsSameAs(station.StationUuid, station.Url))) continue;
            list.Add(AsNew(station, list));
            added++;
        }
        return added;
    }

    private static SavedStation AsNew(SavedStation station, IReadOnlyList<SavedStation> list) => station with
    {
        Id = string.IsNullOrWhiteSpace(station.Id) || list.Any(x => x.Id == station.Id) ? Guid.NewGuid().ToString("N")[..12] : station.Id,
        Name = station.Name.Trim(),
        Url = station.Url.Trim()
    };

    private static void RefuseOtherThanStream(string? url)
    {
        if (!SavedStation.IsStream(url)) throw new ArgumentException("Stream address must be http or https");
    }

    // ---- storage ------------------------------------------------------------------------

    /// <summary>Everything at once, for the move from the walls' own files. Writes the file even if nothing is in it.</summary>
    internal void Set(SharedSettings settings)
    {
        lock (_gate)
        {
            Write(settings);
            _current = settings;
        }
    }

    /// <summary>False when nothing changed.</summary>
    private bool Change(Func<SharedSettings, SharedSettings> change)
    {
        lock (_gate)
        {
            var next = change(_current);
            if (next == _current) return false;
            Write(next);   // first: what could not be saved must not count
            _current = next;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>A damaged file stops the start, as with the list of walls: the next change would overwrite it.</summary>
    private SharedSettings Read()
    {
        var saved = JsonSerializer.Deserialize<SharedSettings>(File.ReadAllText(_file), Json) ??
                    throw new InvalidDataException($"{_file} is empty");
        return saved with
        {
            HomeAssistant = saved.HomeAssistant ?? SharedSettings.Empty.HomeAssistant,
            Ai = saved.Ai ?? new AiAccess(),
            Shares = [.. (saved.Shares ?? []).Select(s => s with { Password = s.Password is { } p ? _passwords.Decrypt(p) : null })],
            Stations = saved.Stations ?? []
        };
    }

    private void Write(SharedSettings settings) => FileHelper.AtomicWriteAllText(_file, JsonSerializer.Serialize(settings with
    {
        Shares = [.. settings.Shares.Select(s => s with { Password = s.Password is { } p ? _passwords.Encrypt(p) : null })]
    }, Json));
}
