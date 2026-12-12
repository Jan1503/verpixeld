namespace verpixeld.Contracts;

/// <summary>How a wall process is started and addressed by the process that manages the walls.</summary>
public static class WallProcess
{
    public const string IdVariable = "VERPIXELD_WALL";
    public const string NameVariable = "VERPIXELD_WALL_NAME";
    public const string PortVariable = "VERPIXELD_WALL_PORT";

    /// <summary>Request header that tells a wall under which address its page was opened.</summary>
    public const string AddressHeader = "X-Wall-Address";
}
