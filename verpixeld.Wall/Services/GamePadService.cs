using System.Threading.Channels;
using PixPlane;
using verpixeld.Hardware;
using verpixeld.Interfaces;

namespace verpixeld.Services;

/// <summary>
///     Plays the game on the wall with the controllers at its receivers. Each packet holds a controller's
///     whole button mask; the difference to the last one becomes key presses and releases of the game.
///     A controller that falls silent lets go of its buttons, so a lost packet never leaves a key held.
/// </summary>
[LogTag("PAD")]
public sealed class GamePadService(PadInput pads, ICanvasContentManager content, ILogger<GamePadService> log) : BackgroundService
{
    private static readonly TimeSpan Silent = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan BindingsAge = TimeSpan.FromSeconds(2);

    private readonly Channel<(string Host, int Pad, PadButtons Buttons)> _inbox =
        Channel.CreateBounded<(string, int, PadButtons)>(new BoundedChannelOptions(256)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest
        });

    private readonly Dictionary<(string Host, int Pad), (PadButtons Held, DateTime Seen)> _held = [];
    private string? _canvas;
    private List<GamePadBindings.Binding> _bindings = [];
    private DateTime _bindingsAt = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        void Queue(string host, int pad, PadButtons buttons) => _inbox.Writer.TryWrite((host, pad, buttons));
        pads.State += Queue;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(stop);
                tick.CancelAfter(500);
                try
                {
                    var (host, pad, buttons) = await _inbox.Reader.ReadAsync(tick.Token);
                    Apply((host, pad), buttons);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }

                foreach (var (key, state) in _held.ToList())
                    if (state.Held != PadButtons.None && DateTime.UtcNow - state.Seen > Silent)
                        Apply(key, PadButtons.None);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            pads.State -= Queue;
        }
    }

    private void Apply((string Host, int Pad) key, PadButtons now)
    {
        var before = _held.GetValueOrDefault(key).Held;
        _held[key] = (now, DateTime.UtcNow);
        var changed = before ^ now;
        if (changed == PadButtons.None) return;
        foreach (var button in Enum.GetValues<PadButtons>())
            if (button != PadButtons.None && changed.HasFlag(button))
                Press(button, PlayerOf(key), now.HasFlag(button));
    }

    // Player 1, 2, ... in the order the controllers first pressed something.
    private readonly List<(string Host, int Pad)> _players = [];

    private int PlayerOf((string Host, int Pad) key)
    {
        var at = _players.IndexOf(key);
        if (at < 0)
        {
            _players.Add(key);
            at = _players.Count - 1;
            log.LogInformation("Controller {Pad} at {Host} is player {Player}", key.Pad, key.Host, at + 1);
        }
        return at + 1;
    }

    private void Press(PadButtons button, int player, bool down)
    {
        var padKey = GamePadBindings.KeyOf(button, player);
        RefreshBindings();
        if (_canvas == null) return;
        foreach (var method in GamePadBindings.Resolve(_bindings, button, player, down))
        {
            try
            {
                content.InvokeMethod(_canvas, method);
                log.LogDebug("Player {Player} {Key} {Phase} → {Method}", player, padKey, down ? "down" : "up", method);
            }
            catch (Exception ex)
            {
                log.LogDebug("{Key} → {Method} on {Canvas}: {Message}", padKey, method, _canvas, ex.Message);
                _bindingsAt = DateTime.MinValue;
            }
        }
    }

    // The first canvas whose extension has controls; looked up again every two seconds.
    private void RefreshBindings()
    {
        if (DateTime.UtcNow - _bindingsAt < BindingsAge) return;
        _bindingsAt = DateTime.UtcNow;
        var before = _canvas;
        _canvas = null;
        _bindings = [];
        foreach (var c in content.GetAllContents().OrderBy(c => c.CanvasName, StringComparer.Ordinal))
        {
            List<GamePadBindings.Binding> found;
            try
            {
                found = GamePadBindings.FromMethods(content.GetAvailableMethods(c.CanvasName)
                    .Select(m => (m.Name, (string?)m.Category, m.KeyboardShortcut)));
            }
            catch (Exception)
            {
                continue;
            }

            if (found.Count == 0) continue;
            if (before != c.CanvasName) log.LogInformation("Controllers play {Canvas}", c.CanvasName);
            _canvas = c.CanvasName;
            _bindings = found;
            return;
        }
    }
}
