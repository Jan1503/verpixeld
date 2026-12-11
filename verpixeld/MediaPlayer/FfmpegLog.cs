using System.Text.RegularExpressions;

namespace verpixeld.MediaPlayer;

/// <summary>Which of FFmpeg's messages belong in the log, and in what form.</summary>
public static partial class FfmpegLog
{
    private const int LongUrl = 100;
    private static readonly string[] Trouble = ["error", "failed", "invalid", "unable", "refused", "pulse"];

    /// <summary>The line to log, or null when it is not about trouble.</summary>
    public static string? Line(string line)
    {
        // Every segment of an HLS stream on YouTube: the old connection is gone, FFmpeg opens a new one itself.
        if (line.Contains("keepalive request failed", StringComparison.OrdinalIgnoreCase)) return null;
        // The banner names libpulse.
        if (line.TrimStart().StartsWith("configuration:", StringComparison.Ordinal)) return null;
        // Judged without the addresses: a signed one can contain any word.
        if (!Trouble.Any(w => Url().Replace(line, "").Contains(w, StringComparison.OrdinalIgnoreCase))) return null;
        return Url().Replace(line, m => m.Length <= LongUrl ? m.Value : m.Value[..(LongUrl - 20)] + "…");
    }

    [GeneratedRegex(@"https?://[^\s'""]+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();
}
