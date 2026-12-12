using verpixeld.Hardware;
using verpixeld.Services;
using verpixeld.Walls;

namespace verpixeld.WebApi;

/// <summary>What the orchestrator asks and tells this wall. Not for anybody else: every call needs the secret.</summary>
public static class InternalEndpoints
{
    public static void MapInternalEndpoints(this WebApplication app)
    {
        var output = app.Services.GetRequiredService<OutputRuntime>();
        var render = app.Services.GetRequiredService<IRenderService>();
        var group = app.MapGroup("").AddEndpointFilter(async (context, next) =>
            WallScope.IsSecret(context.HttpContext.Request.Headers[WallProcess.SecretHeader].FirstOrDefault())
                ? await next(context)
                : Results.NotFound());

        group.MapGet(WallProcess.StatusPath, () => Results.Json(new WallStatus(
            output.Width, output.Height, Math.Round(render.CurrentFps, 1), output.Mode,
            output.Mode == "network" ? output.Network.StreamTargets().Select(p => p.Host).ToList() : [])));

        group.MapPut(WallProcess.SharedPath, (WallShared shared) =>
        {
            WallScope.Update(shared);
            return Results.NoContent();
        });
    }
}
