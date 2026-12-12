using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using PixTone;

namespace verpixeld.Orchestrator;

/// <summary>
///     What the walls hear from the panels. Remembers their names, and follows a panel that changed its address: a
///     board that answers on the old one but reports another moves there if it answers with the same name; one that
///     is gone for 15 s is looked for by its name in the subnet, once a minute.
/// </summary>
[LogTag("PANELS")]
public sealed class PanelWatch(PanelStore store, PanelLender lender, WallProcesses walls, ILogger<PanelWatch> log)
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan HandoverTime = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<string, (PanelReport Report, DateTime At)> _last = [];
    private readonly Dictionary<string, DateTime> _goneSince = [];
    private DateTime _nextSearch = DateTime.MinValue;

    /// <summary>
    ///     From the wall the panel shows, else from the one whose sound it plays. A wall that just got the panel has
    ///     not heard from it yet; until then the last word of the former one counts.
    /// </summary>
    public PanelReport? ReportOf(Panel panel)
    {
        var report = Ask(lender.ControlledBy(panel.Host)) ?? Ask(panel.SoundWall);
        if (report is { LastSeenSeconds: not null })
        {
            _last[panel.Host] = (report, DateTime.UtcNow);
            return report;
        }
        return _last.TryGetValue(panel.Host, out var last) && DateTime.UtcNow - last.At < HandoverTime ? last.Report : report;

        PanelReport? Ask(string? wall) =>
            wall == null ? null : walls.StatusOf(wall).Status?.Panels?.FirstOrDefault(r => r.Host == panel.Host);
    }

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Every, stop).ConfigureAwait(false);
                await LookAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                log.LogWarning("{Message}", e.Message);
            }
        }
    }

    private async Task LookAsync(CancellationToken stop)
    {
        List<Panel> gone = [];
        foreach (var panel in store.Current.Panels.Where(p => p.Enabled))
        {
            if (ReportOf(panel) is not { } report) continue;
            if (!report.Online)
            {
                if (_goneSince.TryAdd(panel.Host, DateTime.UtcNow)) continue;
                if (panel.Name.Length > 0 && DateTime.UtcNow - _goneSince[panel.Host] > TimeSpan.FromSeconds(15)) gone.Add(panel);
                continue;
            }
            _goneSince.Remove(panel.Host);
            if (report.Name.Length == 0) continue;
            if (report.Name != panel.Name) store.Update(panel.Host, p => p with { Name = report.Name });
            if (report.ReportedHost == panel.Host || !CanMoveTo(report.ReportedHost)) continue;
            var there = await AudioDiscovery.QueryStatusAsync(report.ReportedHost, ct: stop).ConfigureAwait(false);
            if (PanelStore.SameName(there?.Name, report.Name)) await MoveAsync(panel, report.ReportedHost, "it reports that address");
        }

        if (gone.Count == 0 || DateTime.UtcNow < _nextSearch) return;
        _nextSearch = DateTime.UtcNow.AddMinutes(1);
        var found = await AudioDiscovery.ScanAsync(TimeSpan.FromSeconds(3), stop).ConfigureAwait(false);
        foreach (var panel in gone)
            if (found.FirstOrDefault(f => PanelStore.SameName(f.Name, panel.Name) && CanMoveTo(f.Host)) is { } match)
                await MoveAsync(panel, match.Host, "found by its name");
    }

    private bool CanMoveTo(string host) => IsUsable(host) && store.Current.Panels.All(p => p.Host != host);

    private async Task MoveAsync(Panel panel, string host, string why)
    {
        _goneSince.Remove(panel.Host);
        if (!store.Update(panel.Host, p => p with { Host = host })) return;
        log.LogInformation("{Name} moved from {Old} to {New} ({Why})", panel.Name, panel.Host, host, why);
        await lender.ApplyAsync().ConfigureAwait(false);
    }

    /// <summary>A LAN address a panel can be reached on (no loopback, no Docker bridge).</summary>
    internal static bool IsUsable(string host) =>
        IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork &&
        !IPAddress.IsLoopback(ip) && !host.StartsWith("172.17.", StringComparison.Ordinal);
}
