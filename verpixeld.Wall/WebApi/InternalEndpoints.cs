using CanvasManagement;
using verpixeld.Hardware;
using verpixeld.Interfaces;
using verpixeld.MediaPlayer.Audio;
using verpixeld.Services;
using verpixeld.Walls;

namespace verpixeld.WebApi;

/// <summary>What the orchestrator asks and tells this wall. Not for anybody else: every call needs the secret.</summary>
public static class InternalEndpoints
{
    public static void MapInternalEndpoints(this WebApplication app)
    {
        var output = app.Services.GetRequiredService<OutputRuntime>();
        var panels = app.Services.GetRequiredService<PixToneOutputService>();
        var render = app.Services.GetRequiredService<IRenderService>();
        var canvases = app.Services.GetRequiredService<CanvasManager>();
        var night = app.Services.GetRequiredService<INightModeManager>();
        var group = app.MapGroup("").AddEndpointFilter(async (context, next) =>
            WallScope.IsSecret(context.HttpContext.Request.Headers[WallProcess.SecretHeader].FirstOrDefault())
                ? await next(context)
                : Results.NotFound());

        group.MapGet(WallProcess.StatusPath, () => Results.Json(Status()));

        group.MapPut(WallProcess.LightPath, (WallLight light) =>
        {
            // The schedule first: switched off it leaves the level, switched on it would undo one set before.
            if (light.NightMode is { } schedule) night.SetEnabled(schedule);
            if (light.Brightness is { } percent) night.Dim(percent / 100.0);
            if (light.On is { } on) night.SwitchWall(on);
            return Results.Json(Status());
        });

        group.MapPut(WallProcess.SharedPath, (WallShared shared) =>
        {
            WallScope.Update(shared);
            return Results.NoContent();
        });

        // The answer means: nothing is sent any more to panels that are not in the list.
        group.MapPut(WallProcess.PanelsPath, (WallPanels lent) =>
        {
            panels.Lend(lent);
            return Results.NoContent();
        });

        WallStatus Status()
        {
            var on = canvases.Brightness > 0.005f;
            var level = on ? canvases.Brightness : night.OwnBrightness;
            return new WallStatus(output.Width, output.Height, Math.Round(render.CurrentFps, 1), output.Mode,
                output.Mode == "network" ? output.Network.StreamTargets().Select(p => p.Host).ToList() : [],
                panels.Panels,
                new WallLight(on, Math.Clamp((int)Math.Round(level * 100), 1, 100), night.GetConfiguration().Enabled));
        }
    }
}
