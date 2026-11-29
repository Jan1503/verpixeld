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
