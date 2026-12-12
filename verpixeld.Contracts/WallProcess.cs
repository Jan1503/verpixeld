namespace verpixeld.Contracts;

/// <summary>How the orchestrator starts a wall process and talks to it.</summary>
public static class WallProcess
{
    /// <summary>
    ///     Every request to <c>/internal/…</c> of a wall carries its <see cref="WallStart.Secret" /> in this header.
    ///     The orchestrator never passes it on from outside.
    /// </summary>
    public const string SecretHeader = "X-Wall-Secret";

    /// <summary>GET, answers a <see cref="WallStatus" />.</summary>
    public const string StatusPath = "/internal/status";

    /// <summary>PUT, a <see cref="WallShared" />.</summary>
    public const string SharedPath = "/internal/shared";

    /// <summary>PUT: <see cref="WallPanels" />, every two seconds.</summary>
    public const string PanelsPath = "/internal/panels";

    /// <summary>PUT: a <see cref="WallLight" />, answers a <see cref="WallStatus" />.</summary>
    public const string LightPath = "/internal/light";

    /// <summary>Letters, digits and hyphens: an id is a folder name and part of an address.</summary>
    public static bool IsValidId(string? id) =>
        id is { Length: > 0 and <= 24 } && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-') &&
        id[0] != '-' && id[^1] != '-';
}
