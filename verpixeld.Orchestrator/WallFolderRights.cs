using System.Runtime.Versioning;

namespace verpixeld.Orchestrator;

/// <summary>
///     On a Pi the LED library gives up root once it has the pins, so a wall started as root goes on as another
///     user and could not save into a folder root made. A wall's folder is therefore as open as the Data folder.
/// </summary>
public static class WallFolderRights
{
    public static void Apply(InstallPaths paths, string folder)
    {
        if (OperatingSystem.IsWindows() || InstallPaths.RunningInContainer()) return;   // nothing changes the user there
        try
        {
            var mode = File.GetUnixFileMode(paths.Data);
            if (mode.HasFlag(UnixFileMode.OtherWrite)) Open(new DirectoryInfo(folder), mode);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[WALLS] WARN could not set the rights of {folder}: {e.Message}");
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static void Open(DirectoryInfo folder, UnixFileMode mode)
    {
        const UnixFileMode readWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead |
                                       UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;
        folder.UnixFileMode = mode;
        foreach (var file in folder.EnumerateFiles()) file.UnixFileMode |= mode & readWrite;
        foreach (var inner in folder.EnumerateDirectories()) Open(inner, mode);
    }
}
