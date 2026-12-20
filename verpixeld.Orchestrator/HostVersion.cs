using System.Reflection;

namespace verpixeld.Orchestrator;

/// <summary>What other programs may expect of this host.</summary>
public static class HostVersion
{
    /// <summary>
    ///     Goes up when the HTTP API learns something remote controls rely on.
    ///     1: /api/state, /api/state/events, /api/show, the id of the host.
    ///     2: alarms, spectrum, queue, shuffle and repeat in the state; /api/announce, /api/identify, /api/spectrum,
    ///        /api/alarms/enabled, a queue that takes files and searches, "seconds" for toasts.
    ///     3: dashboards of Home Assistant: /api/homeassistant/dashboards and the extension "HA Dashboard".
    /// </summary>
    public const int Api = 3;

    public static string Text { get; } =
        typeof(HostVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
}
