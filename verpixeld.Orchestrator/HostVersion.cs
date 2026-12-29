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
    ///     4: /api/canvas/{name}/extension: settings, presets and actions of the extension on a canvas, in place of
    ///        assign, stop, configure, invoke and methods under /api/layout; "settings" of a content in the state.
    /// </summary>
    public const int Api = 4;

    public static string Text { get; } =
        typeof(HostVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
}
