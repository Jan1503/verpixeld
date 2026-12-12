using System.Text.Json.Nodes;
using verpixeld.Configuration;

namespace verpixeld.Tests;

public sealed class AppSettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "settings-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void A_wall_keeps_its_settings_in_its_own_folder()
    {
        var home = Path.Combine(AppContext.BaseDirectory, "Data", "Walls", "test");
        Assert.Equal(Path.Combine(home, "Config", "appsettings.json"), AppSettingsStore.ConfigPath);
        Assert.Equal(Path.Combine(home, "Data", "Layouts"), AppPaths.LayoutsDir);
        Assert.Equal(Path.Combine(home, "Config", "seam.json"), AppPaths.ResolveWritableConfigFile("seam.json", "x.json"));
    }

    [Fact]
    public void Plugins_and_media_are_shared()
    {
        Assert.False(AppPaths.RunningInContainer());
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Extensions"), AppPaths.ExtensionsDir);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Filters"), AppPaths.FiltersDir);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Fonts"), AppPaths.FontsDir);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "Media"), AppPaths.MediaDir);
    }

    [Fact]
    public void Saving_one_section_keeps_the_others_and_the_version_before()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "appsettings.json");
        File.WriteAllText(file, """
            { // by hand
              "Network": { "Host": "10.0.0.1" } }
            """);
        var settings = new SettingsFile(file);
        Parallel.For(0, 20, i => settings.Update(root => SettingsFile.Section(root, "App")["N" + i] = i));
        var saved = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Equal("10.0.0.1", (string?)saved["Network"]!["Host"]);
        Assert.Equal(20, saved["App"]!.AsObject().Count);
        Assert.True(File.Exists(file + ".backup"));
    }
}
