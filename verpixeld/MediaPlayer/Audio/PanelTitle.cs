using System.Text.RegularExpressions;

namespace verpixeld.MediaPlayer.Audio;

/// <summary>
///     Titles for the audio panels. A stream's title is often taken from its address, and camera addresses
///     carry user names and passwords ("rtsp://user:pass@cam/…", "flv?…&amp;user=…&amp;password=…"). Panels
///     show the title on screen and in their /status, so credentials are cut out before it leaves.
/// </summary>
public static partial class PanelTitle
{
    [GeneratedRegex(@"(?i)(?<=[?&;])(user|username|usr|password|passwd|pwd|pass|token|key|apikey|api_key|auth|secret|sig|signature)=[^&;\s]*")]
    private static partial Regex SecretParameter();

    [GeneratedRegex(@"(?<=//)[^/@\s]+@")]
    private static partial Regex UserInfo();

    /// <summary>
    ///     "Artist - Title" for the panels, which split it into two lines. Nothing is added when the artist is
    ///     unknown or the title already names it (video titles are often "Artist - Song" already).
    ///     YouTube's auto channels end in " - Topic"; that part is no artist.
    /// </summary>
    public static string WithArtist(string? artist, string? title)
    {
        var t = (title ?? "").Trim();
        var a = (artist ?? "").Trim();
        if (a.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase)) a = a[..^8].Trim();
        if (a.Length == 0) return t;
        if (t.Length == 0) return a;
        if (t.Contains(" - ") || t.Contains(a, StringComparison.OrdinalIgnoreCase)) return t;
        return $"{a} - {t}";
    }

    public static string? Clean(string? title)
    {
        if (string.IsNullOrEmpty(title)) return title;
        var t = UserInfo().Replace(title, "");
        if (!SecretParameter().IsMatch(t)) return t;
        // A query with secrets: the part before it is the readable name (e.g. "flv" or "stream.m3u8").
        var q = t.IndexOf('?');
        if (q > 0) return t[..q];
        return SecretParameter().Replace(t, m => m.Value[..(m.Value.IndexOf('=') + 1)] + "***");
    }
}
