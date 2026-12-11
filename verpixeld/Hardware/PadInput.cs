using PixPlane;

namespace verpixeld.Hardware;

/// <summary>
///     Game controllers at the receivers of this wall: each packet carries the whole button mask of one
///     controller. Raised on a panel's send thread, so handlers only queue the work.
/// </summary>
public sealed class PadInput
{
    public event Action<string, int, PadButtons>? State;

    public void Publish(string host, int pad, PadButtons buttons) => State?.Invoke(host, pad, buttons);
}
