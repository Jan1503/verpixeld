using PixTone;

namespace verpixeld.Orchestrator;

/// <summary>
///     Sends the doorbell and the smoke alarm (<c>VALR</c>) to every panel with a full screen, whichever wall it
///     shows and whether that wall runs; a board with a small text screen (Phosphor) gets the smoke alarm only.
///     Once a second, and at once when something changes: the packet says what is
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
    private readonly Dictionary<string, int> _screens = [];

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

    /// <summary>
    ///     What a panel with this screen gets: 2 everything, 1 smoke (a doorbell as "none"), 0 nothing.
    /// </summary>
    internal static byte[]? PacketFor(int screen, byte[] packet) => screen switch
    {
        >= 2 => packet,
        1 => packet[8] == 1 ? PixToneProtocol.AlertPacket(0, 0, 0, null) : packet,
        _ => null
    };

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
                _screens[panel.Host] = report.Screen;
            }
            if (PacketFor(_screens.GetValueOrDefault(panel.Host, 2), packet) is not { } own) continue;
            if (!_senders.TryGetValue(panel.Host, out var sender)) _senders[panel.Host] = sender = new PixToneSender(panel.Host);
            try { sender.SendControl(own); }
            catch (System.Net.Sockets.SocketException e) { _log.LogDebug("{Host}: {Message}", panel.Host, e.Message); }
        }
    }
}
