using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using verpixeld.Services;
using verpixeld.Walls;

namespace verpixeld.MediaPlayer;

/// <summary>SMB addresses of a share.</summary>
public static class NetworkShareUrls
{
    /// <summary>For FFmpeg: smb://[domain;]user:pass@server/share/path</summary>
    public static string SmbUrl(this NetworkShare share, string relativePath)
    {
        var sb = new StringBuilder("smb://");

        // Add credentials if present
        if (!string.IsNullOrEmpty(share.Username))
        {
            if (!string.IsNullOrEmpty(share.Domain))
            {
                sb.Append(HttpUtility.UrlEncode(share.Domain));
                sb.Append(';');
            }

            sb.Append(HttpUtility.UrlEncode(share.Username));

            if (!string.IsNullOrEmpty(share.Password))
            {
                sb.Append(':');
                sb.Append(HttpUtility.UrlEncode(share.Password));
            }

            sb.Append('@');
        }

        // Server and share path
        sb.Append(share.Server);
        sb.Append('/');
        sb.Append(share.SharePath.TrimStart('/'));

        // Relative path to file (URL-encode each path component)
        if (!string.IsNullOrEmpty(relativePath))
        {
            if (!share.SharePath.EndsWith('/') && !relativePath.StartsWith('/')) sb.Append('/');
            // Encode each path component separately to preserve slashes
            var encodedPath = string.Join("/",
                relativePath.TrimStart('/').Split('/').Select(part => Uri.EscapeDataString(part)));
            sb.Append(encodedPath);
        }

        return sb.ToString();
    }

    /// <summary>To show, without the password.</summary>
    public static string DisplayUrl(this NetworkShare share) => (share with { Password = null }).SmbUrl("");
}

/// <summary>
///     Cached browse result with timestamp
/// </summary>
public class CachedBrowseResult
{
    public BrowseResult Result { get; set; } = new();
    public DateTime CachedAt { get; set; } = DateTime.UtcNow;

    public bool IsExpired(TimeSpan maxAge)
    {
        return DateTime.UtcNow - CachedAt > maxAge;
    }
}

/// <summary>
///     Finds and browses the SMB shares. They are kept for all walls by the orchestrator (<see cref="WallScope.Shared" />).
/// </summary>
[LogTag("NETWORK")]
public class NetworkShareService
{
    private readonly ILogger<NetworkShareService> _log;

    // Directory cache: key = "shareId:path"
    private readonly Dictionary<string, CachedBrowseResult> _browseCache = new();
    private readonly TimeSpan _cacheExpiration = TimeSpan.FromMinutes(5);
    private readonly object _cacheLock = new();

    private IReadOnlyList<NetworkShare> _shares = WallScope.Shared.Shares;

    public NetworkShareService(ILogger<NetworkShareService> log)
    {
        _log = log;
        _log.LogInformation("{Count} network share(s)", _shares.Count);
        WallScope.SharedChanged += () =>
        {
            if (ReferenceEquals(_shares, WallScope.Shared.Shares)) return;
            _shares = WallScope.Shared.Shares;
            ClearCache();   // the same id may be another folder now
        };
    }

    public IReadOnlyList<NetworkShare> Shares => _shares;

    /// <summary>
    ///     Get a share by ID
    /// </summary>
    public NetworkShare? GetShare(string id)
    {
        return _shares.FirstOrDefault(s => s.Id == id);
    }

    public string? FindShareId(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return _shares.FirstOrDefault(s =>
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    /// <summary>
    ///     Get the default share
    /// </summary>
    public NetworkShare? GetDefaultShare()
    {
        return _shares.FirstOrDefault(s => s.IsDefault) ?? _shares.FirstOrDefault();
    }

    /// <summary>
    ///     Build full SMB URL for a file on a share
    /// </summary>
    public string? BuildFileUrl(string shareId, string relativePath)
    {
        return GetShare(shareId)?.SmbUrl(relativePath);
    }

    /// <summary>
    ///     Test connection to a share using smbclient
    /// </summary>
    public async Task<(bool Success, string Message)> TestConnectionAsync(string shareId)
    {
        var share = GetShare(shareId);
        if (share == null) return (false, "Share not found");

        try
        {
            var authArgs = BuildSmbClientAuthArgs(share);
            var uncPath = $"//{share.Server}/{share.SharePath}";

            var psi = new ProcessStartInfo("smbclient");
            psi.ArgumentList.Add(uncPath);
            foreach (var arg in authArgs) psi.ArgumentList.Add(arg);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("ls");
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;

            using var proc = Process.Start(psi);
            if (proc == null) return (false, "Failed to start smbclient");

            var output = await proc.StandardOutput.ReadToEndAsync();
            var error = await proc.StandardError.ReadToEndAsync();

            await proc.WaitForExitAsync();

            if (proc.ExitCode == 0) return (true, "Connection successful");

            return (false, $"Connection failed: {error}");
        }
        catch (Exception ex)
        {
            return (false, $"Error: {ex.Message}");
        }
    }

    /// <summary>
    ///     Browse a directory on a share
    /// </summary>
    public async Task<BrowseResult> BrowseDirectoryAsync(string shareId, string subPath = "", bool forceRefresh = false)
    {
        var share = GetShare(shareId);
        if (share == null) return new BrowseResult { Path = subPath };

        var cacheKey = $"{shareId}:{subPath}";

        // Check cache first (unless force refresh)
        if (!forceRefresh)
        {
            lock (_cacheLock)
            {
                if (_browseCache.TryGetValue(cacheKey, out var cached) && !cached.IsExpired(_cacheExpiration))
                {
                    _log.LogInformation("Cache hit: {SubPath} (cached {Value}s ago)", subPath, (int)(DateTime.UtcNow - cached.CachedAt).TotalSeconds);
                    return cached.Result with { FromCache = true };
                }
            }
        }
        else
        {
            _log.LogInformation("Force refresh: {SubPath}", subPath);
        }

        var result = await BrowseSmbDirectoryAsync(share, subPath);

        // Cache the result
        lock (_cacheLock)
        {
            _browseCache[cacheKey] = new CachedBrowseResult { Result = result };
        }

        return result;
    }

    /// <summary>
    ///     Clear directory cache
    /// </summary>
    public void ClearCache(string? shareId = null)
    {
        lock (_cacheLock)
        {
            if (shareId == null)
            {
                var count = _browseCache.Count;
                _browseCache.Clear();
                _log.LogInformation("Cleared {Count} cached directories", count);
            }
            else
            {
                var keysToRemove = _browseCache.Keys.Where(k => k.StartsWith($"{shareId}:")).ToList();
                foreach (var key in keysToRemove) _browseCache.Remove(key);
                _log.LogInformation("Cleared {Count} cached directories for share {ShareId}", keysToRemove.Count, shareId);
            }
        }
    }

    /// <summary>
    ///     Get cache statistics
    /// </summary>
    public (int TotalEntries, int ExpiredEntries) GetCacheStats()
    {
        lock (_cacheLock)
        {
            var total = _browseCache.Count;
            var expired = _browseCache.Values.Count(c => c.IsExpired(_cacheExpiration));
            return (total, expired);
        }
    }

    /// <summary>
    ///     Browse SMB directory using smbclient
    /// </summary>
    private async Task<BrowseResult> BrowseSmbDirectoryAsync(NetworkShare share, string subPath)
    {
        var result = new BrowseResult { Path = subPath };
        var videoExtensions = new[] { ".mp4", ".mkv", ".avi", ".webm", ".mov", ".flv", ".m4v", ".wmv", ".ts", ".m2ts" };
        var audioExtensions = new[] { ".mp3", ".wav", ".flac", ".ogg", ".aac", ".m4a", ".wma", ".opus" };

        try
        {
            var authArgs = BuildSmbClientAuthArgs(share);
            var uncPath = $"//{share.Server}/{share.SharePath}";

            // Build smbclient command to list directory
            var lsPath = string.IsNullOrEmpty(subPath) ? "" : subPath.Replace("/", "\\");
            var displayPath = $"{uncPath}/{subPath}".Replace("//", "/");
            _log.LogInformation("Browsing: {DisplayPath}", displayPath);

            var psi = new ProcessStartInfo("smbclient");
            psi.ArgumentList.Add(uncPath);
            foreach (var arg in authArgs) psi.ArgumentList.Add(arg);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(string.IsNullOrEmpty(lsPath) ? "ls" : $"cd \"{lsPath}\"; ls");
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;

            using var proc = Process.Start(psi);
            if (proc == null) return result;

            var output = await proc.StandardOutput.ReadToEndAsync();
            var error = await proc.StandardError.ReadToEndAsync();

            await proc.WaitForExitAsync();

            // Parse smbclient output (format: "  filename                          D        0  Mon Jan 01 00:00:00 2024")
            // D = directory, A = archive (file), H = hidden, S = system, R = read-only
            foreach (var line in output.Split('\n'))
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                // Skip known non-file lines
                if (trimmed.StartsWith("Try ") ||
                    trimmed.Contains("blocks of size") ||
                    trimmed.Contains("blocks available") ||
                    trimmed.StartsWith("smb:") ||
                    trimmed.Contains("NT_STATUS"))
                {
                    if (trimmed.StartsWith("Try ") || trimmed.Contains("NT_STATUS"))
                        _log.LogInformation("Could not parse line: {Trimmed}", trimmed);
                    continue;
                }

                // Parse the line - format varies but generally:
                // "  filename                          D        0  Mon Jan 01 00:00:00 2024"
                // The attributes (D, A, H, etc.) appear after the filename, before the size

                // Find where attributes start (single letters followed by spaces then a number)
                var match = Regex.Match(trimmed,
                    @"^(.+?)\s+([DAHSR]+)\s+(\d+)\s+\w{3}\s+\w{3}\s+\d+\s+\d{2}:\d{2}:\d{2}\s+\d{4}");

                if (!match.Success)
                    // Try alternate format without attributes visible
                    match = Regex.Match(trimmed,
                        @"^(.+?)\s+(\d+)\s+\w{3}\s+\w{3}\s+\d+\s+\d{2}:\d{2}:\d{2}\s+\d{4}");

                if (!match.Success) continue;

                var name = match.Groups[1].Value.Trim();
                var isDirectory = match.Groups.Count > 3 && match.Groups[2].Value.Contains('D');

                // Skip . and .. entries
                if (name == "." || name == "..") continue;

                var fullPath = string.IsNullOrEmpty(subPath) ? name : $"{subPath}/{name}";

                if (isDirectory)
                {
                    result.Directories.Add(new DirectoryEntry { Name = name, Path = fullPath });
                }
                else
                {
                    var ext = Path.GetExtension(name).ToLowerInvariant();
                    if (videoExtensions.Contains(ext))
                        result.Videos.Add(new VideoEntry { Name = name, Path = fullPath });
                    else if (audioExtensions.Contains(ext))
                        result.AudioFiles.Add(new AudioEntry { Name = name, Path = fullPath });
                }
            }

            result.Directories = result.Directories.OrderBy(d => d.Name).ToList();
            result.Videos = result.Videos.OrderBy(v => v.Name).ToList();
            result.AudioFiles = result.AudioFiles.OrderBy(a => a.Name).ToList();

            _log.LogInformation("Found {Count} directories, {Count2} videos, {Count3} audio files", result.Directories.Count, result.Videos.Count, result.AudioFiles.Count);
        }
        catch (Exception ex)
        {
            _log.LogError("Error browsing SMB: {Message}", ex.Message);
        }

        return result;
    }

    /// <summary>
    ///     Build smbclient authentication arguments
    /// </summary>
    private List<string> BuildSmbClientAuthArgs(NetworkShare share)
    {
        var args = new List<string>();

        if (!string.IsNullOrEmpty(share.Username))
        {
            args.Add("-U");
            var userArg = string.IsNullOrEmpty(share.Domain)
                ? $"{share.Username}%{share.Password}"
                : $"{share.Domain}\\{share.Username}%{share.Password}";
            args.Add(userArg);
        }
        else
        {
            args.Add("-N"); // No password (guest)
        }

        return args;
    }
}

/// <summary>
///     Result of browsing a directory
/// </summary>
public record BrowseResult
{
    public string Path { get; set; } = "";
    public List<DirectoryEntry> Directories { get; set; } = new();
    public List<VideoEntry> Videos { get; set; } = new();
    public List<AudioEntry> AudioFiles { get; set; } = new();
    public bool FromCache { get; set; }
}

/// <summary>
///     Directory entry in a browse result
/// </summary>
public record DirectoryEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
}

/// <summary>
///     Video entry in a browse result
/// </summary>
public record VideoEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
}

/// <summary>
///     Audio entry in a browse result
/// </summary>
public record AudioEntry
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
}
