namespace verpixeld.Contracts;

/// <summary>How a wall process is started and addressed by the process that manages the walls.</summary>
public static class WallProcess
{
    /// <summary>Argument of a wall process. It then reads one line, a <see cref="WallStart" /> as JSON, from standard input.</summary>
    public const string Argument = "--wall";

    /// <summary>Request header that tells a wall under which address its page was opened.</summary>
    public const string AddressHeader = "X-Wall-Address";
}
