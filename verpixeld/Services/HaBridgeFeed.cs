using System.Globalization;
using CanvasManagement.Interfaces;

namespace verpixeld.Services;

/// <summary>
///     Hands what the Home Assistant client receives on to <see cref="HomeAssistantBridge" />, where the
///     extensions on the wall read it, and fetches the history their graphs ask for.
/// </summary>
[LogTag("HA")]
public sealed class HaBridgeFeed : BackgroundService
{
    private const int HistoryHours = 6;

    private readonly HomeAssistantService _ha;
    private readonly ILogger<HaBridgeFeed> _log;

    public HaBridgeFeed(HomeAssistantService ha, ILogger<HaBridgeFeed> log)
    {
        _ha = ha;
        _log = log;
        _ha.ConnectedChanged += connected => HomeAssistantBridge.Connected = connected;
        _ha.Cleared += HomeAssistantBridge.Clear;
        _ha.EntityStored += Store;
        _ha.NotificationReceived += (title, message, id) => HomeAssistantBridge.RaiseNotification(title, message, id);
    }

    private static void Store(HaState s)
    {
        HomeAssistantBridge.Set(s.EntityId, s.State, s.Unit, s.FriendlyName, s.Icon, s.DeviceClass, s.LastChangedUtc);
        HomeAssistantBridge.SetExtra(s.EntityId, new Dictionary<string, string>(s.Attributes, StringComparer.OrdinalIgnoreCase));
        // Numeric samples are only kept for entities a graph is watching.
        if (double.TryParse(s.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            HomeAssistantBridge.AddSample(s.EntityId, number, s.LastChangedUtc ?? DateTime.UtcNow);
    }

    /// <summary>Gives graphs real depth at once and after a restart; live samples are appended in between.</summary>
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            if (!_ha.Connected) continue;
            foreach (var id in HomeAssistantBridge.GetUnseededWatched())
            {
                var samples = await _ha.HistoryAsync(id, HistoryHours, ct);
                if (samples is { Count: > 0 }) HomeAssistantBridge.SeedHistory(id, samples.Select(s => new HaSample(s.Utc, s.Value)));
                // Also after a failure, so Home Assistant is not asked again and again; live samples still come in.
                HomeAssistantBridge.MarkSeeded(id);
                if (samples != null) _log.LogInformation("Seeded {Count} history points for {EntityId}", samples.Count, id);
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
