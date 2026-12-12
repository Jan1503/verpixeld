using PixTone;

namespace verpixeld.Orchestrator;

/// <summary>
///     Sends the doorbell and the smoke alarm (<c>VALR</c>) to every panel with a full screen, whichever wall it
///     shows and whether that wall runs. Once a second, and at once when something changes: the packet says what is
///     the case now, so a lost one does not matter.
/// </summary>
[LogTag("PANELS")]
public sealed class PanelAlerts
{
    private readonly PanelStore _store;
    private readonly PanelHomeService _home;
    private readonly Func<Panel, PanelReport?> _reportOf;
    private readonly ILogger<PanelAlerts> _log;
    private readonly SemaphoreSlim _now = new(0, 1);
    private readonly Dictionary<string, PixToneSender> _senders = [];
    private readonly HashSet<string> _withoutScreen = [];

    public PanelAlerts(PanelStore store, PanelHomeService home, Func<Panel, PanelReport?> reportOf, ILogger<PanelAlerts> log)
    {
        _store = store;
        _home = home;
        _reportOf = reportOf;
        _log = log;
        home.AlertChanged += () =>
        {
            try { _now.Release(); }
            catch (SemaphoreFullException) { /* already on its way */ }
        };
    }

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                Send(_home.AlertPacket());
                await _now.WaitAsync(1000, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                _log.LogWarning("alert: {Message}", e.Message);
                await Task.Delay(1000, CancellationToken.None).ConfigureAwait(false);
            }
        }
        foreach (var sender in _senders.Values) sender.Dispose();
    }

    private void Send(byte[] packet)
    {
        var panels = _store.Current.Panels.Where(p => p.Enabled).ToList();
        foreach (var gone in _senders.Keys.Where(h => panels.All(p => p.Host != h)).ToList())
        {
            _senders[gone].Dispose();
            _senders.Remove(gone);
        }
        foreach (var panel in panels)
        {
            // Nobody reports while its wall is down; then what it was before counts.
            if (_reportOf(panel) is { Online: true } report)
            {
                if (report.Screen < 2) _withoutScreen.Add(panel.Host);
                else _withoutScreen.Remove(panel.Host);
            }
            if (_withoutScreen.Contains(panel.Host)) continue;
            if (!_senders.TryGetValue(panel.Host, out var sender)) _senders[panel.Host] = sender = new PixToneSender(panel.Host);
            try { sender.SendControl(packet); }
            catch (System.Net.Sockets.SocketException e) { _log.LogDebug("{Host}: {Message}", panel.Host, e.Message); }
        }
    }
}
