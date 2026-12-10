using YouTubeMusicAPI.Client;
using YouTubeMusicAPI.Models.Search;

namespace verpixeld.Services;

/// <summary>
///     Searches YouTube Music for songs or music videos and returns playable URLs.
///     Uses the YouTubeMusicAPI NuGet package (no API key required).
/// </summary>
[LogTag("MUSIC")]
public class MusicSearchService
{
    private readonly ILogger<MusicSearchService> _log;

    private readonly YouTubeMusicClient _client;

    public MusicSearchService(ILogger<MusicSearchService> log)
    {
        _log = log;
        _client = new YouTubeMusicClient();
        _log.LogInformation("YouTube Music search service initialized");
    }

    /// <summary>
    ///     Search for a song/video and return the top result as a playable YouTube Music URL.
    /// </summary>
    /// <param name="query">Search query</param>
    /// <param name="preferVideo">If true, search for music videos instead of songs</param>
    public async Task<MusicSearchResult?> SearchAndGetUrlAsync(string query, bool preferVideo = false)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;

        try
        {
            var category = preferVideo ? SearchCategory.Videos : SearchCategory.Songs;
            _log.LogInformation("Searching ({Category}): \"{Query}\"", category, query);

            var searchResults = _client.SearchAsync(query, category);
            var items = await searchResults.FetchItemsAsync(0, 5);

            if (items == null || items.Count == 0)
            {
                _log.LogInformation("No results found");
                return null;
            }

            if (preferVideo)
            {
                var video = items.Cast<VideoSearchResult>().FirstOrDefault();
                if (video == null) return null;

                var url = $"https://music.youtube.com/watch?v={video.Id}";
                var artists = string.Join(", ", video.Artists.Select(a => a.Name));
                _log.LogInformation("Found video: \"{Name}\" by {Artists} → {Url}", video.Name, artists, url);

                return new MusicSearchResult
                {
                    Url = url,
                    Title = video.Name,
                    Artist = artists,
                    Id = video.Id,
                    Duration = video.Duration,
                    Type = "video"
                };
            }
            else
            {
                var song = items.Cast<SongSearchResult>().FirstOrDefault();
                if (song == null) return null;

                var url = $"https://music.youtube.com/watch?v={song.Id}";
                var artists = string.Join(", ", song.Artists.Select(a => a.Name));
                _log.LogInformation("Found song: \"{Name}\" by {Artists} → {Url}", song.Name, artists, url);

                return new MusicSearchResult
                {
                    Url = url,
                    Title = song.Name,
                    Artist = artists,
                    Album = song.Album?.Name,
                    Id = song.Id,
                    Duration = song.Duration,
                    Type = "song"
                };
            }
        }
        catch (Exception ex)
        {
            _log.LogError("Search error: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Search for songs or music videos and return multiple results.
    /// </summary>
    /// <param name="query">Search query</param>
    /// <param name="maxResults">Maximum number of results</param>
    /// <param name="preferVideo">If true, search for music videos instead of songs</param>
    /// <summary>
    ///     Searches YouTube Music. A failed request is tried once more; if that fails too the error goes to the
    ///     caller (it used to come back as an empty list, which looked like "nothing found").
    /// </summary>
    public async Task<List<MusicSearchResult>> SearchAsync(string query, int maxResults = 10, bool preferVideo = false)
    {
        try
        {
            return await SearchOnceAsync(query, maxResults, preferVideo);
        }
        catch (Exception ex)
        {
            _log.LogWarning("Search failed, trying again: {Message}", ex.Message);
            await Task.Delay(400);
        }
        try
        {
            return await SearchOnceAsync(query, maxResults, preferVideo);
        }
        catch (Exception ex)
        {
            // The same answer fails the same way when one entry cannot be read ("Required token is null"):
            // the other category comes from another list.
            _log.LogWarning("Search failed again ({Message}); trying {Other}", ex.Message, preferVideo ? "songs" : "videos");
            return await SearchOnceAsync(query, maxResults, !preferVideo);
        }
    }

    private async Task<List<MusicSearchResult>> SearchOnceAsync(string query, int maxResults, bool preferVideo)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new List<MusicSearchResult>();

        {
            var category = preferVideo ? SearchCategory.Videos : SearchCategory.Songs;
            _log.LogInformation("Searching ({Category}, max {MaxResults}): \"{Query}\"", category, maxResults, query);

            var searchResults = _client.SearchAsync(query, category);
            var items = await searchResults.FetchItemsAsync(0, maxResults);

            if (items == null || items.Count == 0)
                return new List<MusicSearchResult>();

            if (preferVideo)
            {
                return items.Cast<VideoSearchResult>().Select(video => new MusicSearchResult
                {
                    Url = $"https://music.youtube.com/watch?v={video.Id}",
                    Title = video.Name,
                    Artist = VideoArtists(video.Artists.Select(a => a.Name)),
                    Id = video.Id,
                    Duration = video.Duration,
                    Type = "video"
                }).ToList();
            }
            else
            {
                return items.Cast<SongSearchResult>().Select(song => new MusicSearchResult
                {
                    Url = $"https://music.youtube.com/watch?v={song.Id}",
                    Title = song.Name,
                    Artist = string.Join(", ", song.Artists.Select(a => a.Name)),
                    Album = song.Album?.Name,
                    Id = song.Id,
                    Duration = song.Duration,
                    Type = "song"
                }).ToList();
            }
        }
    }

    // For videos YouTube Music puts the view count among the artists ("Tiësto, 2.3M views"): that is no artist.
    private static string VideoArtists(IEnumerable<string> names) =>
        string.Join(", ", names.Where(n => !string.IsNullOrWhiteSpace(n) &&
                                           !System.Text.RegularExpressions.Regex.IsMatch(n.Trim(),
                                               @"^[\d.,]+\s*[KMB]?\s*(views|Aufrufe)$",
                                               System.Text.RegularExpressions.RegexOptions.IgnoreCase)));
}

public class MusicSearchResult
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string? Album { get; set; }
    public string Id { get; set; } = "";
    public TimeSpan Duration { get; set; }
    /// <summary>"song" or "video"</summary>
    public string Type { get; set; } = "song";
}
