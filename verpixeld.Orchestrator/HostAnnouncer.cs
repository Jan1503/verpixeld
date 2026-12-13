using System.Text.Json;

namespace verpixeld.Orchestrator;

/// <summary>
///     Tells Home Assistant where this host is, so its verpixeld integration can offer to set it up: a retained
///     message over the connection that is there anyway. Network discovery does not work from a container.
/// </summary>
public sealed class HostAnnouncer
{
    private readonly HomeAssistantService _ha;
    private readonly WallStore _store;
    private readonly ILogger<HostAnnouncer> _log;

    public HostAnnouncer(HomeAssistantService ha, WallStore store, ILogger<HostAnnouncer> log)
    {
        (_ha, _store, _log) = (ha, store, log);
        ha.ConnectedChanged += connected => { if (connected) Tell(); };
        store.AddressChanged += Tell;
    }

    /// <summary>Topic and text; null while nobody opened the page, for then the address is not known.</summary>
    internal static (string Topic, string Text)? Message(WallStore store) => store.Address is not { Length: > 0 } address
        ? null
        : ($"verpixeld/host/{store.HostId}", JsonSerializer.Serialize(new
        {
            id = store.HostId, url = address, version = HostVersion.Text, api = HostVersion.Api
        }));

    private void Tell()
    {
        if (!_ha.Connected || Message(_store) is not { } message) return;
        _ = Task.Run(async () =>
        {
            try { await _ha.PublishMqttAsync(message.Topic, message.Text, retain: true); }
            catch (Exception e) { _log.LogDebug("not announced: {Message}", e.Message); }
        });
    }
}
