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
        Assert.Empty(References(typeof(HomeAssistantService)).Except(["verpixeld.Contracts"]));

    /// <summary>The tag attribute is found wherever the class lives, not only next to the logger.</summary>
    [Theory]
    [InlineData(typeof(HomeAssistantService), "HA")]
    [InlineData(typeof(Walls.WallEndpoints), "WALLS")]
    [InlineData(typeof(verpixeld.Services.AlertService), "ALERT")]
    public void Log_tags_do_not_depend_on_the_project(Type type, string tag) =>
        Assert.Equal(tag, HostLoggerProvider.Tag(type.FullName!));
}
