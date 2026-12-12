namespace verpixeld.Orchestrator;

/// <summary>
///     Creates the folders all walls share and, in a container, brings the image's Extensions, Filters and Fonts
///     onto the Data volume.
/// </summary>
public static class SharedFolders
{
    /// <param name="appDir">Folder of the program, with the shipped Extensions, Filters and Fonts.</param>
    public static void Prepare(InstallPaths paths, string appDir)
    {
        Directory.CreateDirectory(paths.Config);
        Directory.CreateDirectory(paths.Walls);
        Directory.CreateDirectory(paths.Media);
        Directory.CreateDirectory(paths.Extensions);
        Directory.CreateDirectory(paths.Filters);
        Directory.CreateDirectory(paths.Fonts);
        if (InstallPaths.RunningInContainer())
        {
            Seed(Path.Combine(appDir, "Extensions"), paths.Extensions);
            Seed(Path.Combine(appDir, "Filters"), paths.Filters);
            Seed(Path.Combine(appDir, "Fonts"), paths.Fonts);
        }
        else
            // In a container Media is a mount, often a read-only one.
            foreach (var kind in (string[])["Videos", "Music", "Audio"])
                Directory.CreateDirectory(Path.Combine(paths.Media, kind));
    }

    private static void Seed(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        var n = Sync(from, to);
        if (n > 0) Console.WriteLine($"[DATA] updated {n} file(s) in {to}");
    }

    /// <summary>
    ///     Missing files are added and shipped binaries replaced when they differ, so a plugin update is not stuck
    ///     behind the first seed. Files the user dropped in stay.
    /// </summary>
    internal static int Sync(string from, string to)
    {
        Directory.CreateDirectory(to);
        var n = 0;
        foreach (var file in Directory.GetFiles(from))
        {
            var target = Path.Combine(to, Path.GetFileName(file));
            if (File.Exists(target) && !ShouldReplace(file, target)) continue;
            File.Copy(file, target, overwrite: true);
            n++;
        }
        return n + Directory.GetDirectories(from).Sum(dir => Sync(dir, Path.Combine(to, Path.GetFileName(dir))));
    }

    private static bool ShouldReplace(string from, string to) =>
        Path.GetExtension(from).ToLowerInvariant() is ".dll" or ".pdb" or ".so" or ".json" &&
        (new FileInfo(from).Length != new FileInfo(to).Length ||
         !File.ReadAllBytes(from).AsSpan().SequenceEqual(File.ReadAllBytes(to)));
}
