using System.Text.Json;
using verpixeld.Orchestrator;

namespace verpixeld.Tests;

public sealed class PanelMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "panels-" + Guid.NewGuid().ToString("N"));

    public PanelMigrationTests()
    {
        Write("Config/orchestrator.json", JsonSerializer.Serialize(new WallList
        {
            DefaultWall = "living",
            Walls = [new Wall("hallway", "Hallway", HaNames.Original), new Wall("living", "Living room", HaNames.Original)]
        }));
    }

    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string path, string text)
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private PanelList Run()
    {
        var paths = new InstallPaths(_root);
        return PanelMigration.Run(paths, new WallStore(paths), _ => { }).Current;
    }

    [Fact]
    public void Panels_of_all_walls_come_together()
    {
        const string living = """
            { "PixTone": { "Host": "10.0.0.9", "Selected": true, "WallPreview": true, "PreviewFps": 25, "PreviewFill": true, "Panels": [
                { "Host": " 10.0.0.1 ", "Name": "Desk", "Enabled": true, "Audio": true, "PreviewWidth": 999, "FollowsWall": true },
                { "Host": "10.0.0.1" }, { "Host": "nowhere" },
                { "Host": "10.0.0.2", "Name": "Kitchen", "Enabled": false, "Audio": true } ] } }
            """;
        Write("Data/Walls/living/Config/appsettings.json", living);
        Write("Data/Walls/living/Data/panel_home.json", """{ "Favorites": [ "light.desk" ] }""");
        Write("Data/Walls/hallway/Config/appsettings.json", """
            { "PixTone": { "WallPreview": false, "Panels": [
                { "Host": "10.0.0.1", "Enabled": true, "Audio": true },
                { "Host": "10.0.0.2", "Enabled": true },
                { "Host": "10.0.0.3", "Enabled": true, "Audio": true } ] } }
            """);

        var list = Run();
        Assert.Equal(
        [
            new Panel("10.0.0.1", "Desk", "living", "living", true, 480, true),
            new Panel("10.0.0.2", "Kitchen", "hallway"),   // the default wall had it switched off
            new Panel("10.0.0.3", "", "hallway", "hallway")
        ], list.Panels);
        Assert.Equal(new PanelPicture(true, 25, true), list.Picture);
        Assert.Contains("light.desk", File.ReadAllText(Path.Combine(_root, "Config", "panel_home.json")));
        Assert.Equal(living, File.ReadAllText(Path.Combine(_root, "Data/Walls/living/Config/appsettings.json")));

        // once only
        Write("Data/Walls/living/Config/appsettings.json", "{}");
        Assert.Equal(list.Panels, Run().Panels);
    }

    [Fact]
    public void The_single_board_of_old_settings_is_kept()
    {
        Write("Data/Walls/living/Config/appsettings.json",
            """{ "Vap1": { "Host": "10.0.0.5", "Selected": true, "PreviewWidth": 240, "PanelFollowsWall": true } }""");
        Write("Data/Walls/hallway/Config/appsettings.json", """{ "PixTone": { "Host": "10.0.0.6", "Selected": false } }""");
        Assert.Equal([new Panel("10.0.0.5", "", "living", "living", true, 240, true), new Panel("10.0.0.6", "", "hallway", null, false)],
            Run().Panels);
    }

    [Fact]
    public void Without_panels_there_is_an_empty_list()
    {
        Assert.Empty(Run().Panels);
        Assert.True(File.Exists(Path.Combine(_root, "Config", "panels.json")));
    }
}
