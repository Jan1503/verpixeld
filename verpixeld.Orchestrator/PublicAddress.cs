namespace verpixeld.Orchestrator;

/// <summary>
///     The address people open verpixeld under (scheme, host and outside port, e.g. https://192.168.1.20:5001).
///     In Docker the program cannot know its outside port, so it takes it from the browser's request for a page
///     and keeps it. Big panels (reTerminal) are given it and use the API through it.
/// </summary>
public static class PublicAddress
{
    /// <summary>"scheme://host[:port]" for a LAN address; null for loopback or a missing host.</summary>
    public static string? FromRequest(string scheme, string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || scheme is not ("http" or "https")) return null;
        if (!Uri.TryCreate($"{scheme}://{host}", UriKind.Absolute, out var uri) || uri.IsLoopback) return null;
        return $"{scheme}://{host}";
    }
}
