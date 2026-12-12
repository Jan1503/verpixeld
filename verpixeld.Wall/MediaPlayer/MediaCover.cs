using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using SkiaSharp;

namespace verpixeld.MediaPlayer;

/// <summary>
///     A picture for what plays (player bar, audio panels): the artwork next to the file as Jellyfin and Kodi
///     save it (Jellyfin's folder.jpg and logo.png first), the cover embedded in the file, or a frame from 10 % into a film chosen by FFmpeg's thumbnail
///     filter (it skips black and blurred frames). A fixed frame a few seconds in was black for most films.
/// </summary>
public static class MediaCover
{
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp"];

    /// <summary>Names next to a file, best first; "{0}" is the file name without extension.</summary>
    private static readonly string[] OwnNames = ["{0}-poster", "{0}-cover", "{0}", "{0}-thumb", "{0}-landscape"];

    /// <summary>Jellyfin's pictures, looked for first (here and, for series, one folder up).</summary>
    private static readonly string[] JellyfinNames = ["folder", "logo"];

    /// <summary>Other names for a folder's picture (Kodi, Plex, Windows).</summary>
    private static readonly string[] FolderNames = ["poster", "cover", "movie", "show", "default", "fanart", "backdrop", "thumb"];

    /// <summary>Longer side of the picture <see cref="FindAsync" /> gives.</summary>
    private const int Size = 600;

    /// <summary>The pictures found so far, and those being made: everyone who asks meanwhile gets the same one.</summary>
    private static readonly ConcurrentDictionary<(string Source, bool Audio), Lazy<Task<string?>>> Known = new();

    /// <summary>One film frame at a time: decoding 4K takes a lot of memory.</summary>
    private static readonly SemaphoreSlim FrameGate = new(1);

    /// <summary>
    ///     The picture as a data URI (JPEG), or null. The web page and every panel ask for it when a title starts, so
    ///     it is made once and kept. A title without one is tried again after a minute.
    /// </summary>
    public static Task<string?> FindAsync(string source, bool audio = false)
    {
        if (string.IsNullOrWhiteSpace(source)) return Task.FromResult<string?>(null);
        if (Known.Count > 100) Known.Clear();
        var key = (source, audio);
        return Known.GetOrAdd(key, k => new Lazy<Task<string?>>(async () =>
        {
            string? picture = null;
            try { picture = await MakeAsync(source, Size, audio).ConfigureAwait(false); }
            catch { /* unreadable file or share: no picture */ }
            if (picture == null)
                _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => Known.TryRemove(k, out var _), TaskScheduler.Default);
            return picture;
        })).Value;
    }

    private static async Task<string?> MakeAsync(string source, int max, bool audio)
    {
        if (!MediaProbeService.IsUrl(source) && File.Exists(source))
        {
            if (FindNextTo(source) is { } image && Resize(await File.ReadAllBytesAsync(image), max) is { } jpeg)
                return DataUri(jpeg);
            if (await EmbeddedAsync(source, max) is { } embedded) return DataUri(embedded);
            if (audio) return null;
        }
        await FrameGate.WaitAsync();
        try { return await FrameAsync(source, max); }
        finally { FrameGate.Release(); }
    }

    /// <summary>A folder's own picture (folder.jpg, logo.png, poster.jpg …), for library tiles; null when none.</summary>
    public static string? FindForFolder(string dir)
    {
        string[] files;
        try { files = Directory.GetFiles(dir); }
        catch { return null; }
        foreach (var b in JellyfinNames.Concat(FolderNames))
            foreach (var ext in Extensions)
            {
                var hit = files.FirstOrDefault(f => string.Equals(Path.GetFileName(f), b + ext, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
        return null;
    }

    /// <summary>Subfolders people keep an album's scans in.</summary>
    private static readonly string[] ScanFolders = ["cover", "covers", "artwork", "scans", "art"];

    /// <summary>At most this many FFmpeg runs for library tiles at a time (a page asks for many at once).</summary>
    private static readonly SemaphoreSlim EmbeddedGate = new(3);

    /// <summary>
    ///     An album's front scan when it has no folder.jpg: "Deep Dance 60 - Front.jpg" in the folder or in its
    ///     Cover subfolder. Any other picture is left alone (back, CD, adverts of the download).
    /// </summary>
    internal static string? FindFrontScan(string dir)
    {
        try
        {
            if (Front(dir) is { } here) return here;
            return Directory.GetDirectories(dir)
                .Where(d => ScanFolders.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                .Select(d => FindForFolder(d) ?? Front(d))
                .FirstOrDefault(f => f != null);
        }
        catch
        {
            return null;
        }

        static string? Front(string d) => Directory.GetFiles(d)
            .Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase) &&
                        System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileNameWithoutExtension(f), @"(?i)(?<!\p{L})front(?!\p{L})"))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>The first track of an album folder, or of its first CD folder; null for folders of folders.</summary>
    internal static string? FirstTrack(string dir)
    {
        try
        {
            if (First(dir) is { } here) return here;
            return Directory.GetDirectories(dir)
                .Where(d => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d), @"(?i)^(cd|dis[ck])[\s_-]*\d+"))
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .Select(First)
                .FirstOrDefault(f => f != null);
        }
        catch
        {
            return null;
        }

        static string? First(string d) => Directory.GetFiles(d)
            .Where(IsAudioFile)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>The cover stored in an album folder's first track, as JPEG.</summary>
    public static async Task<byte[]?> AlbumEmbeddedAsync(string dir, int max)
    {
        if (FirstTrack(dir) is not { } track) return null;
        await EmbeddedGate.WaitAsync();
        try { return await EmbeddedAsync(track, max); }
        finally { EmbeddedGate.Release(); }
    }

    private static bool IsAudioFile(string file) =>
        Configuration.MediaLibrary.AudioExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    /// <summary>A picture file for this media file: its own, its folder's, the season's or the show's.</summary>
    internal static string? FindNextTo(string mediaFile)
    {
        var dir = Path.GetDirectoryName(mediaFile);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
        var name = Path.GetFileNameWithoutExtension(mediaFile);
        string[] files;
        try { files = Directory.GetFiles(dir); }
        catch { return null; }

        string? Pick(IEnumerable<string> baseNames, string[] inFolder)
        {
            foreach (var b in baseNames)
                foreach (var ext in Extensions)
                {
                    var hit = inFolder.FirstOrDefault(f =>
                        string.Equals(Path.GetFileName(f), b + ext, StringComparison.OrdinalIgnoreCase));
                    if (hit != null) return hit;
                }
            return null;
        }

        // A series: Show/Season 1/episode.mkv; the show folder holds its pictures and "season01-poster.jpg".
        var parent = Path.GetDirectoryName(dir);
        string[] up = [];
        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
        {
            try { up = Directory.GetFiles(parent); }
            catch { up = []; }
        }
        var season = SeasonNumber(Path.GetFileName(dir));

        // Jellyfin first (folder.jpg, logo.png): here, then the show's for an episode in a season folder.
        if (Pick(JellyfinNames, files) is { } jelly) return jelly;
        if (season != null && Pick(JellyfinNames, up) is { } showJelly) return showJelly;
        if (Pick(OwnNames.Select(n => string.Format(CultureInfo.InvariantCulture, n, name)), files) is { } own) return own;
        if (Pick(FolderNames, files) is { } folder) return folder;
        if (season != null &&
            Pick([$"season{season:00}-poster", $"season{season:00}", $"season{season}-poster"], up) is { } s)
            return s;
        return season != null ? Pick(FolderNames, up) : null;
    }

    private static int? SeasonNumber(string folder)
    {
        var digits = new string(folder.Where(char.IsDigit).ToArray());
        return folder.Contains("season", StringComparison.OrdinalIgnoreCase) || folder.Contains("staffel", StringComparison.OrdinalIgnoreCase)
            ? int.TryParse(digits, out var n) ? n : null
            : null;
    }

    /// <summary>
    ///     The cover stored in the file (attached picture of MKV, MP4, MP3, FLAC). In a music file every video
    ///     stream is a picture: only the first is taken, as FFmpeg's mjpeg output fails with more than one.
    /// </summary>
    private static Task<byte[]?> EmbeddedAsync(string file, int max) =>
        RunFfmpegAsync($"-v error -i \"{file}\" {(IsAudioFile(file) ? "-map 0:v:0" : "-map 0:v -map -0:V")} -frames:v 1 " +
                       $"-vf \"scale='min({max},iw)':-2\" -f mjpeg -");

    /// <summary>A telling frame from about 10 % into the film (at least 30 s, at most 10 min).</summary>
    private static async Task<string?> FrameAsync(string source, int max)
    {
        var duration = await DurationAsync(source);
        var at = duration > 0 ? Math.Clamp(duration * 0.1, 30, 600) : 30;
        if (duration > 0 && at > duration - 5) at = Math.Max(0, duration / 2);
        var jpeg = await RunFfmpegAsync(FrameArgs(source, at, max));
        return jpeg == null ? null : DataUri(jpeg);
    }

    /// <summary>
    ///     "thumbnail" holds all its 50 frames in memory, so they are scaled first: 4K frames took 1.8 GB. Few decoder
    ///     threads for the same reason, and the seek stops at a key frame instead of decoding up to the exact second.
    /// </summary>
    internal static string FrameArgs(string source, double at, int max) => string.Create(CultureInfo.InvariantCulture,
        $"-v error -threads 2 -noaccurate_seek -ss {at:0.#} -i \"{source}\" -an -sn " +
        $"-vf \"scale='min({max},iw)':-2,thumbnail=50\" -frames:v 1 -f mjpeg -");

    private static async Task<double> DurationAsync(string source)
    {
        try
        {
            var psi = new ProcessStartInfo("ffprobe", $"-v error -show_entries format=duration -of csv=p=0 \"{source}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return 0;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var end = cts.Token.Register(() => Kill(p));
            var text = await p.StandardOutput.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static async Task<byte[]?> RunFfmpegAsync(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("ffmpeg", args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var end = cts.Token.Register(() => Kill(p));
            using var ms = new MemoryStream();
            _ = p.StandardError.ReadToEndAsync(cts.Token);
            await p.StandardOutput.BaseStream.CopyToAsync(ms, cts.Token);
            await p.WaitForExitAsync(cts.Token);
            return ms.Length > 500 ? ms.ToArray() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Too slow: without this FFmpeg would go on in the background, with all its memory.</summary>
    private static void Kill(Process p)
    {
        try { p.Kill(true); } catch { /* ended meanwhile */ }
    }

    /// <summary>A picture file scaled to fit <paramref name="max" />, as JPEG.</summary>
    internal static byte[]? Resize(byte[] image, int max)
    {
        try
        {
            using var bmp = PanelJpeg.Decode(image);
            if (bmp == null || bmp.Width < 2 || bmp.Height < 2) return null;
            var scale = Math.Min(1f, max / (float)Math.Max(bmp.Width, bmp.Height));
            var w = Math.Max(1, (int)(bmp.Width * scale));
            var h = Math.Max(1, (int)(bmp.Height * scale));
            using var scaled = bmp.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            using var img = SKImage.FromBitmap(scaled ?? bmp);
            using var data = img.Encode(SKEncodedImageFormat.Jpeg, 85);
            return data.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static string DataUri(byte[] jpeg) => "data:image/jpeg;base64," + Convert.ToBase64String(jpeg);
}
