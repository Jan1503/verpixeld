using System.Text.Json.Nodes;
using verpixeld.Configuration;

namespace verpixeld.Services;

/// <summary>
///     The address people open verpixeld's web UI under (scheme, host and outside port, e.g.
///     https://192.168.10.64:5006). In Docker verpixeld cannot know its outside port, so it takes it from the
///     browser's request for the page and keeps it. Big panels (reTerminal) get it as 'VAPI' and use the API
///     through it: radio search, music, library, layouts, alarms.
/// </summary>
public static class PublicAddress
{
    /// <summary>Requests the panel service forwards carry this; they never change the address.</summary>
    public const string ProxyHeader = "X-Panel-Proxy";

    private static string? _url;
    private static readonly object Gate = new();

    static PublicAddress()
    {
        try
        {
            var section = AppSettingsStore.Get<Stored>("PixTone");
            _url = string.IsNullOrWhiteSpace(section.HostUrl) ? null : section.HostUrl;
        }
        catch
        {
            _url = null;
        }
    }

    public static string? Url => _url;

    /// <summary>Notes the address from a browser's request for the page.</summary>
    public static void Note(HttpRequest request)
    {
        if (request.Headers.ContainsKey(ProxyHeader)) return;
        if (!(request.Path == "/" || request.Path.StartsWithSegments("/index.html"))) return;
        // A managed wall is opened through the process that manages it, which says under which address.
        var url = Walls.WallScope.Managed
            ? request.Headers[WallProcess.AddressHeader].FirstOrDefault()
            : FromRequest(request.Scheme, request.Host.Value);
        if (url == null || url == _url) return;
        lock (Gate)
        {
            if (url == _url) return;
            _url = url;
        }
        try
        {
            AppSettingsStore.Update(root =>
                AppSettingsStore.Set(AppSettingsStore.Section(root, "PixTone"), "HostUrl", JsonValue.Create(url)));
        }
        catch
        {
            // Kept in memory; written again on the next change.
        }
    }

    /// <summary>"scheme://host[:port]" for a LAN address; null for loopback or a missing host.</summary>
    internal static string? FromRequest(string scheme, string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || scheme is not ("http" or "https")) return null;
        if (!Uri.TryCreate($"{scheme}://{host}", UriKind.Absolute, out var uri) || uri.IsLoopback) return null;
        return $"{scheme}://{host}";
    }

    private sealed class Stored
    {
        public string? HostUrl { get; set; }
    }
}
