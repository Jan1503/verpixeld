using System.Reflection;

namespace verpixeld.Orchestrator;

/// <summary>What other programs may expect of this host.</summary>
public static class HostVersion
{
    /// <summary>
    ///     Goes up when the HTTP API learns something remote controls rely on.
    ///     1: /api/state, /api/state/events, /api/show, the id of the host.
    /// </summary>
    public const int Api = 1;

    public static string Text { get; } =
        typeof(HostVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
}
