using System.Runtime.CompilerServices;
using verpixeld.Walls;

namespace verpixeld.Tests;

/// <summary>The wall the test process is: a real one gets this from the orchestrator before anything else runs.</summary>
internal static class TestWall
{
    public const string Secret = "test";

    [ModuleInitializer]
    internal static void Use() => WallScope.Use(new WallStart("test", "Test", 5000, AppContext.BaseDirectory,
        HaNames.Original, true, Secret, new WallShared(null, SharedSettings.Empty), WallPanels.None));
}
