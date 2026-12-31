using System.Text.Json.Nodes;
using PixPlane;
using verpixeld.Configuration;
using verpixeld.Hardware;
using verpixeld.WebApi;

namespace verpixeld.Services;

/// <summary>
///     Follows LED panels whose address changed (a new DHCP lease): one that stopped answering is looked for by its chip
///     id, and its place on the wall goes to the address it has now. A panel that is switched off is looked for less and
///     less often, a search asks every address of its network.
/// </summary>
[LogTag("PANELS")]
public sealed class PanelFollower(OutputRuntime output, ILogger<PanelFollower> log) : BackgroundService
{
    internal TimeSpan Every { get; init; } = TimeSpan.FromSeconds(5);
    internal TimeSpan GoneAfter { get; init; } = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxPause = TimeSpan.FromMinutes(5);

    /// <summary>All panels in the networks of these addresses.</summary>
    internal Func<IEnumerable<string>, CancellationToken, Task<IReadOnlyList<PanelAnnouncement>>> Search { get; init; } =
        (near, stop) => PanelDiscovery.ScanAsync(TimeSpan.FromSeconds(2), httpFallback: false, stop, near);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var gone = new Dictionary<string, DateTime>();   // by chip id
        var searched = "";
        var pause = TimeSpan.Zero;
        var next = DateTime.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Every, stop).ConfigureAwait(false);
                if (!output.OutputEnabled || output.As<NetworkMatrixRenderer>() is not { } net) continue;

                var online = net.PanelStats().Where(p => p.Send?.Online == true).Select(p => p.Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var silent = output.Network.StreamTargets().Where(p => IdOf(p).Length > 0 && !online.Contains(p.Host)).ToList();
                foreach (var id in gone.Keys.Except(silent.Select(IdOf)).ToList()) gone.Remove(id);
                foreach (var p in silent) gone.TryAdd(IdOf(p), DateTime.UtcNow);

                var missing = silent.Where(p => DateTime.UtcNow - gone[IdOf(p)] >= GoneAfter).ToList();
                if (missing.Count == 0) continue;
                // Another panel that is gone, or the same one at another address, is looked for at once.
                var key = string.Join(",", missing.Select(p => IdOf(p) + "@" + p.Host).Order());
                if (key != searched) (searched, pause, next) = (key, TimeSpan.FromSeconds(30), DateTime.MinValue);
                if (DateTime.UtcNow < next) continue;

                var found = await Search(missing.Select(p => p.Host), stop).ConfigureAwait(false);
                pause = pause * 2 < MaxPause ? pause * 2 : MaxPause;
                next = DateTime.UtcNow + pause;

                // As the list is now: it may have been changed during the search.
                var panels = output.Network.StreamTargets();
                var moved = Follow(panels, found);
                if (moved.Count == 0) continue;
                foreach (var (name, from, to) in moved) log.LogInformation("{Name} moved from {Old} to {New}", name, from, to);
                net.Reconfigure(panels, net.TargetMbps, net.ColorBits);
                var saved = output.Network;
                OutputSettingsEndpoints.PersistSection("Network", new Dictionary<string, JsonNode?>
                {
                    ["Host"] = saved.Host, ["Port"] = saved.Port, ["PanelId"] = saved.PanelId,
                    ["Panels"] = NetworkConfigEndpoints.PanelsNode(saved.StreamTargets())
                });
                searched = "";
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                log.LogWarning("Looking for panels: {Message}", e.Message);
            }
        }
    }

    /// <summary>Gives the panels in the list the addresses they were found at; returns those that changed.</summary>
    internal static List<(string Name, string From, string To)> Follow(List<NetworkPanelTarget> panels, IReadOnlyList<PanelAnnouncement> found)
    {
        var moved = new List<(string, string, string)>();
        var before = panels.Select(p => p.Host).ToList();
        for (var i = 0; i < panels.Count; i++)
        {
            var id = IdOf(panels[i]);
            if (id.Length == 0 || found.FirstOrDefault(f => PanelDiscovery.NormalizeId(f.Id) == id) is not { } now) continue;
            if (now.UdpPort > 0) panels[i].Port = now.UdpPort;
            if (Same(now.Host, panels[i].Host)) continue;
            moved.Add((panels[i].Name.Length > 0 ? panels[i].Name : id, before[i], now.Host));
            panels[i].Host = now.Host;
        }

        // The address may be the last known one of a panel that was not found. Two panels at one address would lose
        // one of them its place, so that one waits at an address nobody of the wall has any more.
        foreach (var (_, _, to) in moved)
            if (panels.Where(p => Same(p.Host, to)).ToList() is { Count: > 1 } both &&
                both.FirstOrDefault(p => found.All(f => PanelDiscovery.NormalizeId(f.Id) != IdOf(p))) is { } waiting &&
                before.FirstOrDefault(h => panels.All(p => !Same(p.Host, h))) is { } free)
                waiting.Host = free;
        return moved;

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string IdOf(NetworkPanelTarget panel) => PanelDiscovery.NormalizeId(panel.PanelId);
}
