using System.Reflection;
using System.Text.RegularExpressions;

namespace verpixeld.WebApi;

/// <summary>
///     Web files an extension embeds in a <c>Web/</c> folder (see <c>ExtensionInfoAttribute.SetupPage</c>).
///     Only that folder is served, and only plain file names, so nothing else of the assembly leaks out.
/// </summary>
public static partial class ExtensionWebFile
{
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,80}$")]
    private static partial Regex SafeName();

    public static bool IsSafeName(string file) => SafeName().IsMatch(file) && !file.Contains("..", StringComparison.Ordinal);

    /// <summary>The file's bytes, or null. Embedded resource names are "&lt;root namespace&gt;.Web.&lt;file&gt;".</summary>
    public static byte[]? Read(Assembly assembly, string file)
    {
        var resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(r => r.EndsWith(".Web." + file, StringComparison.OrdinalIgnoreCase));
        if (resource == null) return null;
        using var stream = assembly.GetManifestResourceStream(resource);
        if (stream == null) return null;
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    public static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" => "application/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".json" => "application/json; charset=utf-8",
        _ => "application/octet-stream"
    };
}
