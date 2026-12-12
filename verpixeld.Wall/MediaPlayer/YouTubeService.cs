using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace verpixeld.MediaPlayer;

/// <summary>
/// YouTube video playback support using yt-dlp for URL extraction
/// Supports format selection based on canvas dimensions to save bandwidth
/// </summary>
[LogTag("YOUTUBE")]
public class YouTubeService(ILogger<YouTubeService> log)
{
    private readonly ILogger<YouTubeService> _log = log;

    private static bool? _ytDlpAvailable;
    private static readonly object _lock = new();

    // yt-dlp first picks its own YouTube clients (they need Deno, which the Docker image has). Only if that fails
    // does it try once more with the android client alone. That one was forced as a workaround for a YouTube
    // breakage (https://github.com/yt-dlp/yt-dlp/issues/17456#issuecomment-5325954656), but by now it often gets
    // no audio at all ("Requested format is not available", seen 2026-12-09 with every song of a search).
    private static readonly string?[] ExtractorArgsToTry = [null, "youtube:player_client=android"];

    private sealed record YtDlpRun(int ExitCode, string Output, string Error, bool TimedOut);

    /// <summary>Runs yt-dlp with these arguments, once per entry of <see cref="ExtractorArgsToTry"/> until one succeeds.</summary>
    private async Task<YtDlpRun?> RunYtDlpAsync(IReadOnlyList<string> args, int timeoutMs)
    {
        YtDlpRun? last = null;
        foreach (var extractorArgs in ExtractorArgsToTry)
        {
            if (last != null)
                _log.LogInformation("yt-dlp failed, trying again with {ExtractorArgs}", extractorArgs);

            var psi = new ProcessStartInfo("yt-dlp")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            if (extractorArgs != null)
            {
                psi.ArgumentList.Add("--extractor-args");
                psi.ArgumentList.Add(extractorArgs);
            }
            foreach (var a in args)
                psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc == null)
                return null;

            var outputTask = proc.StandardOutput.ReadToEndAsync();
            var errorTask = proc.StandardError.ReadToEndAsync();
            var exited = proc.WaitForExitAsync();
            if (await Task.WhenAny(exited, Task.Delay(timeoutMs)) != exited)
            {
                try { proc.Kill(true); } catch { /* best effort, nothing to recover */ }
                last = new YtDlpRun(-1, "", "", true);
                continue;
            }

            last = new YtDlpRun(proc.ExitCode, await outputTask, await errorTask, false);
            if (last.ExitCode == 0)
                return last;
        }
        return last;
    }
    
    /// <summary>
    /// Video format information from yt-dlp
    /// </summary>
    public class YouTubeFormat
    {
        public string FormatId { get; set; } = "";
        public string Extension { get; set; } = "";
        public int? Width { get; set; }
        public int? Height { get; set; }
        public double? Fps { get; set; }
        public string? VCodec { get; set; }
        public string? ACodec { get; set; }
        public long? Filesize { get; set; }
        public int? Tbr { get; set; } // Total bitrate
        public int? Vbr { get; set; } // Video bitrate
        public int? Abr { get; set; } // Audio bitrate
        public string? Protocol { get; set; } // https, m3u8_native, ...
        /// <summary>HLS playlist: small segments, fetched without the range rules of the direct googlevideo URLs.</summary>
        public bool IsHls => Protocol != null && Protocol.StartsWith("m3u8", StringComparison.OrdinalIgnoreCase);
        public bool HasVideo => !string.IsNullOrEmpty(VCodec) && VCodec != "none";
        public bool HasAudio => !string.IsNullOrEmpty(ACodec) && ACodec != "none";
        public bool IsCombined => HasVideo && HasAudio;
    }

    /// <summary>
    /// Extracted YouTube video information
    /// </summary>
    public class YouTubeVideoInfo
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? Channel { get; set; }
        public string? Uploader { get; set; }
        public TimeSpan Duration { get; set; }
        public string? Thumbnail { get; set; }
        public List<YouTubeFormat> Formats { get; set; } = new();
        
        // Selected format URLs for playback
        public string? VideoUrl { get; set; }
        public string? AudioUrl { get; set; }
        public bool IsAdaptive => VideoUrl != null && AudioUrl != null && VideoUrl != AudioUrl;
        public YouTubeFormat? SelectedFormat { get; set; }
    }

    /// <summary>
    /// Check if yt-dlp is installed and available
    /// </summary>
    public static bool IsYtDlpAvailable()
    {
        if (_ytDlpAvailable.HasValue)
            return _ytDlpAvailable.Value;

        lock (_lock)
        {
            if (_ytDlpAvailable.HasValue)
                return _ytDlpAvailable.Value;

            try
            {
                var psi = new ProcessStartInfo("yt-dlp", "--version")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null)
                {
                    _ytDlpAvailable = false;
                    return false;
                }

                proc.WaitForExit(5000);
                _ytDlpAvailable = proc.ExitCode == 0;
                
                if (_ytDlpAvailable.Value)
                {
                    var version = proc.StandardOutput.ReadToEnd().Trim();
                    Console.WriteLine($"[YOUTUBE] yt-dlp available: {version}");
                }
                
                return _ytDlpAvailable.Value;
            }
            catch
            {
                _ytDlpAvailable = false;
                return false;
            }
        }
    }

    /// <summary>
    /// Check if URL is a supported YouTube URL
    /// </summary>
    public static bool IsYouTubeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        // Match youtube.com, youtu.be, youtube-nocookie.com, etc.
        var patterns = new[]
        {
            @"(youtube\.com|youtu\.be|youtube-nocookie\.com)",
            @"^https?://(www\.)?(youtube\.com|youtu\.be)/",
        };

        return patterns.Any(p => Regex.IsMatch(url, p, RegexOptions.IgnoreCase));
    }

    /// <summary>
    /// Extract video ID from YouTube URL
    /// </summary>
    public static string? ExtractVideoId(string url)
    {
        // Patterns for YouTube video IDs
        var patterns = new[]
        {
            @"(?:v=|/v/|youtu\.be/|/embed/|/shorts/)([a-zA-Z0-9_-]{11})",
            @"^([a-zA-Z0-9_-]{11})$" // Just the ID
        };

        foreach (var pattern in patterns)
        {
            var match = Regex.Match(url, pattern);
            if (match.Success)
                return match.Groups[1].Value;
        }

        return null;
    }

    /// <summary>
    /// Get video information and available formats
    /// </summary>
    public async Task<YouTubeVideoInfo?> GetVideoInfoAsync(string url)
    {
        if (!IsYtDlpAvailable())
        {
            _log.LogInformation("yt-dlp not available");
            return null;
        }

        try
        {
            _log.LogInformation("Getting video info: {Url}", url);

            // JSON info without downloading, single video only
            var run = await RunYtDlpAsync(["-j", "--no-playlist", "--no-warnings", url], 30000);
            if (run == null)
                return null;

            if (run.TimedOut)
            {
                _log.LogInformation("yt-dlp timed out");
                return null;
            }

            if (run.ExitCode != 0)
            {
                _log.LogError("yt-dlp failed: {Error}", run.Error);
                return null;
            }

            var output = run.Output;

            // Parse JSON output
            using var doc = JsonDocument.Parse(output);
            var root = doc.RootElement;

            var info = new YouTubeVideoInfo
            {
                Id = root.GetProperty("id").GetString() ?? "",
                Title = root.GetProperty("title").GetString() ?? "Unknown",
                Channel = root.TryGetProperty("channel", out var ch) ? ch.GetString() : null,
                Uploader = root.TryGetProperty("uploader", out var up) ? up.GetString() : null,
                Duration = TimeSpan.FromSeconds(root.TryGetProperty("duration", out var dur) ? dur.GetDouble() : 0),
                Thumbnail = root.TryGetProperty("thumbnail", out var thumb) ? thumb.GetString() : null
            };

            // Parse formats
            if (root.TryGetProperty("formats", out var formats))
            {
                foreach (var fmt in formats.EnumerateArray())
                {
                    var format = new YouTubeFormat
                    {
                        FormatId = fmt.TryGetProperty("format_id", out var fid) ? fid.GetString() ?? "" : "",
                        Extension = fmt.TryGetProperty("ext", out var ext) ? ext.GetString() ?? "" : "",
                        Width = fmt.TryGetProperty("width", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : null,
                        Height = fmt.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : null,
                        Fps = fmt.TryGetProperty("fps", out var fps) && fps.ValueKind == JsonValueKind.Number ? fps.GetDouble() : null,
                        VCodec = fmt.TryGetProperty("vcodec", out var vc) ? vc.GetString() : null,
                        ACodec = fmt.TryGetProperty("acodec", out var ac) ? ac.GetString() : null,
                        Filesize = fmt.TryGetProperty("filesize", out var fs) && fs.ValueKind == JsonValueKind.Number ? fs.GetInt64() : null,
                        Tbr = fmt.TryGetProperty("tbr", out var tbr) && tbr.ValueKind == JsonValueKind.Number ? (int)tbr.GetDouble() : null,
                        Vbr = fmt.TryGetProperty("vbr", out var vbr) && vbr.ValueKind == JsonValueKind.Number ? (int)vbr.GetDouble() : null,
                        Abr = fmt.TryGetProperty("abr", out var abr) && abr.ValueKind == JsonValueKind.Number ? (int)abr.GetDouble() : null,
                        Protocol = fmt.TryGetProperty("protocol", out var proto) ? proto.GetString() : null
                    };
                    info.Formats.Add(format);
                }
            }

            _log.LogInformation("Found {Count} formats for: {Title} ({Duration:hh\\:mm\\:ss})", info.Formats.Count, info.Title, info.Duration);
            return info;
        }
        catch (Exception ex)
        {
            _log.LogError("Error getting video info: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Select best format for the given canvas dimensions.
    /// Prefers separate video and audio streams (DASH): the combined format 18 is refused by YouTube's servers
    /// (403) for many videos now. Picks the smallest video that still covers the canvas (720p at most), H.264
    /// before VP9/AV1 at the same size (cheaper to decode). A combined stream is the fallback.
    /// </summary>
    public YouTubeFormat? SelectBestFormat(YouTubeVideoInfo info, int canvasWidth, int canvasHeight)
    {
        if (info.Formats.Count == 0)
            return null;

        const int maxHeight = 720;
        _log.LogInformation("Selecting format for {CanvasWidth}x{CanvasHeight} canvas (up to {MaxHeight}p)", canvasWidth, canvasHeight, maxHeight);

        static int CodecRank(YouTubeFormat f) =>
            f.VCodec != null && f.VCodec.StartsWith("avc", StringComparison.OrdinalIgnoreCase) ? 0
            : f.VCodec != null && f.VCodec.StartsWith("vp", StringComparison.OrdinalIgnoreCase) ? 1 : 2;

        // Depending on the client yt-dlp uses (TVHTML5 since 2026.12), YouTube refuses the direct https URLs
        // (403 for any range) while the HLS playlists of the same video play: those first.
        static int HlsRank(YouTubeFormat f) => f.IsHls ? 0 : 1;

        bool Covers(YouTubeFormat f) => (f.Width ?? 0) >= canvasWidth * 0.9 && (f.Height ?? 0) >= canvasHeight;

        YouTubeFormat? Pick(IEnumerable<YouTubeFormat> list)
        {
            var fit = list.Where(f => f.Height.HasValue && f.Height <= maxHeight).ToList();
            if (fit.Count == 0) return null;
            var covering = fit.Where(Covers).ToList();
            return covering.Count > 0
                ? covering.OrderBy(f => f.Height).ThenBy(HlsRank).ThenBy(CodecRank).ThenByDescending(f => f.Vbr ?? f.Tbr ?? 0).First()
                : fit.OrderByDescending(f => f.Height).ThenBy(HlsRank).ThenBy(CodecRank).ThenByDescending(f => f.Vbr ?? f.Tbr ?? 0).First();
        }

        // Separate video, with an audio-only stream to go with it
        if (info.Formats.Any(f => (f.HasAudio || f.IsHls) && !f.HasVideo))
        {
            var video = Pick(info.Formats.Where(f => f.HasVideo && !f.HasAudio));
            if (video != null)
            {
                _log.LogInformation("Selected adaptive video format: {FormatId} ({Width}x{Height}, {Codec} @ {Value}kbps)", video.FormatId, video.Width, video.Height, video.VCodec, video.Vbr ?? video.Tbr);
                return video;
            }
        }

        var combined = Pick(info.Formats.Where(f => f.IsCombined));
        if (combined != null)
        {
            _log.LogInformation("Selected combined format: {FormatId} ({Width}x{Height} @ {Tbr}kbps)", combined.FormatId, combined.Width, combined.Height, combined.Tbr);
            return combined;
        }

        var anyVideo = info.Formats
            .Where(f => f.HasVideo && f.Height.HasValue)
            .OrderBy(f => Math.Abs((f.Height ?? 0) - canvasHeight))
            .FirstOrDefault();
        if (anyVideo != null)
            _log.LogInformation("Selected fallback format: {FormatId} ({Width}x{Height})", anyVideo.FormatId, anyVideo.Width, anyVideo.Height);
        return anyVideo;
    }

    /// <summary>
    /// Select best audio format for adaptive streams
    /// </summary>
    public YouTubeFormat? SelectBestAudioFormat(YouTubeVideoInfo info)
    {
        // HLS audio first (see SelectBestFormat: the direct URLs may be refused), then AAC/M4A over Opus for
        // FFmpeg compatibility, the best bitrate of those
        // yt-dlp lists HLS audio without a codec (acodec null, vcodec "none"): the higher format id is the
        // better one (233 low, 234 high).
        var hlsAudio = info.Formats
            .Where(f => f.IsHls && f.VCodec == "none" && (f.ACodec == null || f.HasAudio))
            .OrderByDescending(f => int.TryParse(f.FormatId, out var id) ? id : 0)
            .FirstOrDefault();
        if (hlsAudio != null)
        {
            _log.LogInformation("Selected audio format: {FormatId} (HLS)", hlsAudio.FormatId);
            return hlsAudio;
        }

        var audioFormats = info.Formats
            .Where(f => f.HasAudio && !f.HasVideo)
            .Where(f => f.ACodec != null && !f.ACodec.Contains("opus"))
            .OrderByDescending(f => f.Abr ?? f.Tbr ?? 0)
            .ToList();

        // If no AAC/M4A, try Opus
        if (audioFormats.Count == 0)
        {
            audioFormats = info.Formats
                .Where(f => f.HasAudio && !f.HasVideo)
                .OrderByDescending(f => f.Abr ?? f.Tbr ?? 0)
                .ToList();
        }

        var best = audioFormats.FirstOrDefault();
        if (best != null)
        {
            _log.LogInformation("Selected audio format: {FormatId} ({ACodec} @ {Value}kbps, {Protocol})", best.FormatId, best.ACodec, best.Abr ?? best.Tbr, best.Protocol);
        }

        return best;
    }

    /// <summary>
    /// Get direct playback URLs for video and audio
    /// </summary>
    public async Task<(string? videoUrl, string? audioUrl)?> GetPlaybackUrlsAsync(string youtubeUrl, int canvasWidth, int canvasHeight)
    {
        var info = await GetVideoInfoAsync(youtubeUrl);
        if (info == null)
            return null;

        var videoFormat = SelectBestFormat(info, canvasWidth, canvasHeight);
        if (videoFormat == null)
        {
            _log.LogInformation("No suitable video format found");
            return null;
        }

        // Build format selector string for yt-dlp
        string formatSelector;
        YouTubeFormat? audioFormat = null;

        if (videoFormat.IsCombined)
        {
            // Combined stream - "/best" fallback in case the exact itag isn't directly downloadable.
            formatSelector = $"{videoFormat.FormatId}/best";
        }
        else
        {
            // Adaptive stream - need video + audio, with fallbacks to avoid "format not available".
            audioFormat = SelectBestAudioFormat(info);
            formatSelector = audioFormat == null
                ? $"{videoFormat.FormatId}+bestaudio/best"
                : $"{videoFormat.FormatId}+{audioFormat.FormatId}/{videoFormat.FormatId}+bestaudio/best";
        }

        // Get the actual URLs using yt-dlp -g
        try
        {
            _log.LogInformation("Getting playback URL for format: {FormatSelector}", formatSelector);

            // -g: URLs only
            var run = await RunYtDlpAsync(["-g", "--no-playlist", "--no-warnings", "-f", formatSelector, youtubeUrl], 15000);
            if (run == null)
                return null;

            if (run.TimedOut)
            {
                _log.LogInformation("URL extraction timed out");
                return null;
            }

            if (run.ExitCode != 0)
            {
                _log.LogError("URL extraction failed: {Error}", run.Error);
                return null;
            }

            var urls = run.Output.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries);

            if (videoFormat.IsCombined)
            {
                // Single URL for combined stream
                if (urls.Length >= 1)
                {
                    _log.LogInformation("Got combined stream URL");
                    return (urls[0], urls[0]); // Same URL for both
                }
            }
            else
            {
                // Two URLs for adaptive stream (video, then audio)
                if (urls.Length >= 2)
                {
                    _log.LogInformation("Got adaptive stream URLs (video + audio)");
                    return (urls[0], urls[1]);
                }

                // The "/best" fallback may have resolved to a single combined stream.
                if (urls.Length == 1)
                {
                    _log.LogInformation("Fell back to a single combined stream URL");
                    return (urls[0], urls[0]);
                }
            }

            _log.LogInformation("Unexpected URL count: {Length}", urls.Length);
            return null;
        }
        catch (Exception ex)
        {
            _log.LogError("Error getting URLs: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Get a single best URL for FFmpeg (handles muxing of adaptive streams)
    /// Returns format string and URL(s) for FFmpeg command
    /// </summary>
    public async Task<YouTubePlaybackInfo?> GetPlaybackInfoAsync(string youtubeUrl, int canvasWidth, int canvasHeight)
    {
        var info = await GetVideoInfoAsync(youtubeUrl);
        if (info == null)
            return null;

        var videoFormat = SelectBestFormat(info, canvasWidth, canvasHeight);
        if (videoFormat == null)
            return null;

        var result = new YouTubePlaybackInfo
        {
            Title = info.Title,
            Channel = info.Channel ?? info.Uploader,
            Duration = info.Duration,
            Thumbnail = info.Thumbnail,
            VideoId = info.Id
        };

        // Build format selector with robust fallbacks. Requesting a single exact itag often fails with
        // "Requested format is not available" (the format may be SABR/DRM-gated or not directly downloadable);
        // the trailing "/best" guarantees yt-dlp picks something playable.
        string formatSelector;
        if (videoFormat.IsCombined)
        {
            formatSelector = $"{videoFormat.FormatId}/best";
            result.IsAdaptive = false;
        }
        else
        {
            var audioFormat = SelectBestAudioFormat(info);
            formatSelector = audioFormat == null
                ? $"{videoFormat.FormatId}+bestaudio/best"
                : $"{videoFormat.FormatId}+{audioFormat.FormatId}/{videoFormat.FormatId}+bestaudio/best";
            result.IsAdaptive = true;
        }

        result.Format = formatSelector;
        result.Width = videoFormat.Width ?? 0;
        result.Height = videoFormat.Height ?? 0;
        result.Fps = videoFormat.Fps ?? 30;

        // Get URLs
        try
        {
            var run = await RunYtDlpAsync(["-g", "--no-playlist", "--no-warnings", "-f", formatSelector, youtubeUrl], 30000);
            if (run == null || run.ExitCode != 0)
                return null;

            var urls = run.Output.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries);

            if (result.IsAdaptive && urls.Length >= 2)
            {
                result.VideoUrl = urls[0];
                result.AudioUrl = urls[1];
            }
            else if (urls.Length >= 1)
            {
                result.VideoUrl = urls[0];
                result.AudioUrl = urls[0]; // Same for combined
            }
            else
            {
                return null;
            }

            _log.LogInformation("Ready to play: {Title} ({Width}x{Height}, {Value})", result.Title, result.Width, result.Height, (result.IsAdaptive ? "adaptive" : "combined"));
            return result;
        }
        catch (Exception ex)
        {
            _log.LogError("Error: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Get audio-only playback URL using yt-dlp with bestaudio format.
    /// Used for music songs where the user doesn't want album art on the display.
    /// </summary>
    public async Task<YouTubePlaybackInfo?> GetAudioOnlyPlaybackInfoAsync(string youtubeUrl)
    {
        var info = await GetVideoInfoAsync(youtubeUrl);
        if (info == null)
            return null;

        var result = new YouTubePlaybackInfo
        {
            Title = info.Title,
            Channel = info.Channel ?? info.Uploader,
            Duration = info.Duration,
            Thumbnail = info.Thumbnail,
            VideoId = info.Id,
            Format = "bestaudio",
            IsAdaptive = false
        };

        try
        {
            _log.LogInformation("Getting audio-only URL for: {Title}", info.Title);

            // Some songs come without an audio-only format (only a few combined ones are offered): then take
            // the best format with sound; playback drops the picture (-vn).
            var run = await RunYtDlpAsync(["-g", "--no-playlist", "--no-warnings", "-f", "bestaudio[protocol^=m3u8]/bestaudio/best", youtubeUrl], 30000);
            if (run == null)
                return null;

            if (run.ExitCode != 0)
            {
                var err = run.TimedOut ? "timed out" : run.Error.Trim();
                _log.LogWarning("yt-dlp could not get an audio URL ({Code}): {Error}", run.ExitCode,
                    err.Length > 300 ? err[..300] : err);
                return null;
            }

            var url = run.Output.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (string.IsNullOrEmpty(url)) return null;

            result.AudioUrl = url;
            result.VideoUrl = url; // Same URL for audio-only

            _log.LogInformation("Audio-only ready: {Title}", result.Title);
            return result;
        }
        catch (Exception ex)
        {
            _log.LogError("Audio-only error: {Message}", ex.Message);
            return null;
        }
    }
}

/// <summary>
/// Complete playback information for YouTube video
/// </summary>
public class YouTubePlaybackInfo
{
    public string VideoId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Channel { get; set; }
    public TimeSpan Duration { get; set; }
    public string? Thumbnail { get; set; }
    public string Format { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public bool IsAdaptive { get; set; }
    public string? VideoUrl { get; set; }
    public string? AudioUrl { get; set; }
}
