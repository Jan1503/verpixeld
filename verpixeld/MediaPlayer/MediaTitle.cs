using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace verpixeld.MediaPlayer;

/// <summary>
///     A readable title for a film or an episode from what Jellyfin or Kodi keep next to it: the .nfo file
///     ("&lt;title&gt;", year, season and episode), else a folder named "Title (Year)". The tags inside the file
///     often hold the release name ("Alles.Steht.Kopf.2.2024.German.DL.1080p…"), which is no title.
/// </summary>
public static partial class MediaTitle
{
    [GeneratedRegex(@"^(?<name>.+?)\s*\((?<year>(19|20)\d{2})\)")]
    private static partial Regex FolderWithYear();

    [GeneratedRegex(@"\s*[\[{](tmdbid|imdbid|tvdbid|tvmazeid|tmdb|imdb|tvdb)[-=][^\]}]*[\]}]", RegexOptions.IgnoreCase)]
    private static partial Regex IdTag();

    [GeneratedRegex(@"[Ss](?<s>\d{1,2})[Ee](?<e>\d{1,3})")]
    private static partial Regex EpisodeCode();

    /// <summary>The title for this media file, or null when nothing better than the file name is known.</summary>
    public static string? ForFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || MediaProbeService.IsUrl(path) || !File.Exists(path)) return null;
        try
        {
            var dir = Path.GetDirectoryName(path)!;
            var name = Path.GetFileNameWithoutExtension(path);

            // An episode: its own .nfo is an <episodedetails>.
            var own = Path.Combine(dir, name + ".nfo");
            if (File.Exists(own) && Read(own) is { } nfo)
            {
                if (nfo.Root?.Name.LocalName == "episodedetails") return Episode(nfo, dir, name);
                if (Movie(nfo) is { } t) return t;
            }
            // A film: movie.nfo in its folder.
            var movie = Path.Combine(dir, "movie.nfo");
            if (File.Exists(movie) && Read(movie) is { } m && Movie(m) is { } mt) return mt;

            // A series without .nfo: "Show/Season 4/…S04E31…".
            var code = EpisodeCode().Match(name);
            var parent = Path.GetDirectoryName(dir);
            if (code.Success && !string.IsNullOrEmpty(parent) && Path.GetFileName(dir).Contains("season", StringComparison.OrdinalIgnoreCase))
                return $"{Clean(Path.GetFileName(parent))} – S{int.Parse(code.Groups["s"].Value):00}E{int.Parse(code.Groups["e"].Value):00}";

            // A film folder named like Jellyfin does: "Alles steht Kopf 2 (2024) [tmdbid-…]".
            var folder = FolderWithYear().Match(Path.GetFileName(dir));
            if (folder.Success) return $"{Clean(folder.Groups["name"].Value)} ({folder.Groups["year"].Value})";
        }
        catch
        {
            // Unreadable .nfo or folder: the caller falls back to tags or the file name.
        }
        return null;
    }

    private static XDocument? Read(string file)
    {
        try { return XDocument.Load(file); }
        catch { return null; }
    }

    private static string? Value(XDocument doc, string element) =>
        doc.Root?.Element(element)?.Value is { Length: > 0 } v ? v.Trim() : null;

    private static string? Movie(XDocument nfo)
    {
        var title = Value(nfo, "title");
        if (title == null) return null;
        var year = Value(nfo, "year") ?? Value(nfo, "premiered")?[..4];
        return year is { Length: 4 } ? $"{title} ({year})" : title;
    }

    private static string? Episode(XDocument nfo, string dir, string name)
    {
        var title = Value(nfo, "title");
        int.TryParse(Value(nfo, "season"), out var s);
        int.TryParse(Value(nfo, "episode"), out var e);
        var show = Value(nfo, "showtitle");
        if (show == null)
        {
            // tvshow.nfo one or two folders up (Show/tvshow.nfo, Show/Season 1/episode.nfo).
            foreach (var d in new[] { dir, Path.GetDirectoryName(dir) })
            {
                if (string.IsNullOrEmpty(d)) continue;
                var tv = Path.Combine(d, "tvshow.nfo");
                if (File.Exists(tv) && Read(tv) is { } t && Value(t, "title") is { } st) { show = st; break; }
            }
        }
        var code = s > 0 || e > 0 ? $"S{s:00}E{e:00}" : null;
        var parts = new[] { show, code, title }.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return parts.Count > 0 ? string.Join(" – ", parts) : null;
    }

    private static string Clean(string name) => IdTag().Replace(name, "").Trim();
}
