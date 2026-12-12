using System.Text.Json;

namespace verpixeld.Orchestrator;

/// <summary>
///     Until there was shared.json every wall had its own copy of these settings. The first start without that
///     file collects them: of access data the default wall's count, shares and stations of all walls come
///     together. The walls' copies go at the next start (<see cref="WallLeftovers" />).
/// </summary>
public static class SharedMigration
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
    };

    public static SharedStore Run(InstallPaths paths, WallStore walls, Action<string> log)
    {
        var first = !File.Exists(SharedStore.FileIn(paths));
        var store = new SharedStore(paths);
        if (!first) return store;

        var copies = walls.All.OrderByDescending(w => w.Id == walls.Default?.Id)
            .Select(w => ReadCopy(w, walls.FolderOf(w.Id), log)).ToList();
        var ha = Choose("Home Assistant", copies.Select(c => (c.Wall, c.HomeAssistant)), a => a.Token.Length > 0, log);
        var ai = Choose("AI", copies.Select(c => (c.Wall, c.Ai)), a => a.CanMakePictures || a.CanChat, log);

        List<NetworkShare> shares = [];
        List<SavedStation> stations = [];
        foreach (var copy in copies)
        {
            foreach (var share in copy.Shares)
                if (!shares.Exists(s => s.Id == share.Id ||
                                        (s.Server, s.SharePath, s.Username) == (share.Server, share.SharePath, share.Username)))
                    shares.Add(share with { IsDefault = share.IsDefault && !shares.Exists(s => s.IsDefault) });
            SharedStore.AddMissing(stations, copy.Stations);
        }

        store.Set(new SharedSettings(ha ?? SharedSettings.Empty.HomeAssistant, ai ?? new AiAccess(), shares, stations));
        log($"settings for all walls in {SharedStore.FileIn(paths)}: Home Assistant {(ha is { Token.Length: > 0 } ? "yes" : "no")}, " +
            $"AI {(ai is { CanMakePictures: true } or { CanChat: true } ? "yes" : "no")}, {shares.Count} share(s), {stations.Count} station(s)");
        return store;
    }

    /// <summary>The first one that is set up, else the first there is. Says where a wall had something else, not what.</summary>
    private static T? Choose<T>(string what, IEnumerable<(string Wall, T? Value)> copies, Func<T, bool> usable, Action<string> log)
        where T : class
    {
        var all = copies.Where(c => c.Value != null).Select(c => (c.Wall, Value: c.Value!)).ToList();
        if (all.Count == 0) return null;
        var chosen = all[Math.Max(0, all.FindIndex(c => usable(c.Value)))];
        foreach (var (wall, value) in all)
            if (!value.Equals(chosen.Value))
                log($"{what}: '{wall}' had other settings, those of '{chosen.Wall}' count for all walls now");
        return chosen.Value;
    }

    private static Copy ReadCopy(Wall wall, string folder, Action<string> log)
    {
        var config = Path.Combine(folder, "Config");
        var key = SharePasswords.Open(Path.Combine(config, ".share_key"));
        var ha = Read<Settings>(wall.Name, Path.Combine(config, "appsettings.json"), log)?.HomeAssistant;
        var ai = Read<AiAccess>(wall.Name, Path.Combine(config, "ai.json"), log);
        var shares = Read<List<OldShare>>(wall.Name, Path.Combine(config, "network_shares.json"), log) ?? [];
        var stations = Read<OldStations>(wall.Name, Path.Combine(folder, "Data", "radio_stations.json"), log)?.Stations ?? [];
        return new Copy(wall.Name,
            ha == null ? null : new HaAccess(ha.Enabled, ha.BaseUrl ?? SharedSettings.Empty.HomeAssistant.BaseUrl, ha.Token ?? ""),
            ai == null ? null : Complete(ai),
            [.. shares.Where(s => s.Id is { Length: > 0 }).Select(Opened)],
            stations);

        NetworkShare Opened(OldShare s)
        {
            var locked = s.EncryptedPassword is { Length: > 0 } p ? p : null;
            var password = locked == null ? null : key?.Decrypt(locked);
            if (locked != null && password == null)
                log($"share '{s.Name}' of '{wall.Name}': its password cannot be read, please enter it again");
            return new NetworkShare(s.Id!, s.Name ?? "", s.Server ?? "", s.SharePath ?? "", s.Domain, s.Username, password,
                s.IsDefault, s.CreatedAt);
        }
    }

    /// <summary>Null when there is no such file or it is damaged.</summary>
    internal static T? Read<T>(string wall, string file, Action<string> log) where T : class
    {
        if (!File.Exists(file)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json);
        }
        catch (JsonException)
        {
            log($"'{wall}': {Path.GetFileName(file)} cannot be read, skipped");
            return null;
        }
    }

    // The old file holds null where the services fell back to a default.
    private static AiAccess Complete(AiAccess ai)
    {
        var fallback = new AiAccess();
        return ai with
        {
            Provider = ai.Provider ?? fallback.Provider,
            AzureApiVersion = ai.AzureApiVersion ?? fallback.AzureApiVersion,
            OpenAiModel = ai.OpenAiModel ?? fallback.OpenAiModel
        };
    }

    private sealed record Copy(string Wall, HaAccess? HomeAssistant, AiAccess? Ai, List<NetworkShare> Shares, List<SavedStation> Stations);
    private sealed record Settings(OldHomeAssistant? HomeAssistant);
    private sealed record OldHomeAssistant(bool Enabled, string? BaseUrl, string? Token);
    private sealed record OldStations(List<SavedStation>? Stations);

    private sealed record OldShare(string? Id, string? Name, string? Server, string? SharePath, string? Domain,
        string? Username, string? EncryptedPassword, bool IsDefault, DateTime CreatedAt);
}
