using System.Text;

namespace verpixeld.Configuration;

/// <summary>
///     File names for people. Some shares hand names over twice encoded: UTF-8 bytes read as Windows-1252
///     ("Ein Fall fÃ¼r TKKG", "Die drei !! â€“ Toteninsel"). Readable() undoes that for what is shown; the path
///     used to open the file stays as the file system gives it.
/// </summary>
public static class MediaNames
{
    private static readonly Encoding Cp1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    /// <summary>The characters Windows-1252 has above U+00FF.</summary>
    private static readonly HashSet<char> Cp1252High = [.. "€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ"];

    public static string Readable(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        var suspicious = false;
        foreach (var c in name)
        {
            // a character Windows-1252 does not have cannot come from the mix-up: the name is fine as it is
            if (c > 0xFF && !Cp1252High.Contains(c)) return name;
            if (c is 'Ã' or 'Â' or 'â' or 'Ä' or 'Å') suspicious = true;
        }
        if (!suspicious) return name;
        try
        {
            var fixedName = StrictUtf8.GetString(Cp1252.GetBytes(name));
            return fixedName.Length < name.Length ? fixedName : name;
        }
        catch (DecoderFallbackException)
        {
            return name;   // not UTF-8 underneath: a real "Ã" (or the like) stays
        }
    }
}
