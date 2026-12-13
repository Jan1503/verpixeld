using verpixeld.MediaPlayer.Audio;
using verpixeld.Services;
using verpixeld.Walls;

namespace verpixeld.WebApi;

/// <summary>
///     Messages for who is in front of the wall: spoken ones over what plays (<c>/api/announce</c>), its name on the
///     wall itself (<c>/api/identify</c>), and the spectrum of the sound (<c>/api/spectrum</c>).
/// </summary>
public static class AnnounceEndpoints
{
    /// <param name="Url">A sound file (http or https).</param>
    /// <param name="Volume">Of the audio panels while it is heard, 0 to 100.</param>
    public sealed record AnnounceRequest(string? Url, int? Volume);

    public static void MapAnnounceEndpoints(this WebApplication app)
    {
        var announcements = app.Services.GetRequiredService<AnnouncementService>();
        var toasts = app.Services.GetRequiredService<HaToastService>();
        var panels = app.Services.GetRequiredService<PanelBridgeService>();

        app.MapPost("/api/announce", async (AnnounceRequest body, CancellationToken ct) =>
        {
            try
            {
                var length = await announcements.PlayAsync(body.Url ?? "", body.Volume, ct);
                return ApiResponse.Ok(new { seconds = Math.Round(length.TotalSeconds, 1) });
            }
            catch (Exception ex)
            {
                return ApiResponse.Error(ex);
            }
        });

        app.MapDelete("/api/announce", () =>
        {
            announcements.Stop();
            return ApiResponse.Ok("Stopped");
        });

        app.MapPost("/api/identify", () =>
        {
            toasts.Show(WallScope.Name, "This is me", TimeSpan.FromSeconds(8));
            return ApiResponse.Ok("Shown");
        });

        app.MapPost("/api/spectrum", async (bool on) => await panels.SetVisualizerAsync(on)
            ? ApiResponse.Ok(new { on })
            : ApiResponse.Fail("The spectrum could not start."));
    }
}
