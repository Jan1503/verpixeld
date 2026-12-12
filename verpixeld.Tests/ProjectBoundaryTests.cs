using verpixeld.Orchestrator;

namespace verpixeld.Tests;

/// <summary>
///     Which project may use which. Contracts and Common are shared by the orchestrator and the walls, so
///     nothing that belongs to a wall (canvas, output, player) may reach them.
/// </summary>
public sealed class ProjectBoundaryTests
{
    private static string[] References(Type type) => type.Assembly.GetReferencedAssemblies()
        .Select(a => a.Name!).Where(n => !n.StartsWith("System", StringComparison.Ordinal) &&
                                        !n.StartsWith("Microsoft", StringComparison.Ordinal)).ToArray();

    [Fact]
    public void Contracts_stand_alone() => Assert.Empty(References(typeof(WallProcess)));

    [Fact]
    public void Common_knows_the_contracts_at_most() =>
        Assert.Empty(References(typeof(HomeAssistantService)).Except(["verpixeld.Contracts", "SkiaSharp"]));

    /// <summary>The orchestrator holds no wall and a wall knows no orchestrator; they talk over HTTP only.</summary>
    [Fact]
    public void The_orchestrator_and_a_wall_do_not_know_each_other()
    {
        Assert.Empty(References(typeof(WallStore)).Except(["verpixeld.Contracts", "verpixeld.Common", "PixPlane", "PixTone"]));
        Assert.DoesNotContain("verpixeld", References(typeof(Walls.WallScope)));
    }

    /// <summary>The tag attribute is found wherever the class lives, not only next to the logger.</summary>
    [Theory]
    [InlineData(typeof(HomeAssistantService), "HA")]
    [InlineData(typeof(WallEndpoints), "WALLS")]
    [InlineData(typeof(verpixeld.Services.AlertService), "ALERT")]
    public void Log_tags_do_not_depend_on_the_project(Type type, string tag) =>
        Assert.Equal(tag, HostLoggerProvider.Tag(type.FullName!));
}
