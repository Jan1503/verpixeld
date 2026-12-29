using System.Text.Json;
using verpixeld.Layout;
using verpixeld.Services;

namespace verpixeld.WebApi;

/// <summary>Something over the whole wall for a while: <c>/api/show</c>.</summary>
public static class ShowEndpoints
{
    /// <summary>One of <paramref name="Extension" />, <paramref name="Cameras" /> and <paramref name="Image" />.</summary>
    /// <param name="Config">Settings of the extension.</param>
    /// <param name="Cameras">Addresses of one camera, the best first.</param>
    /// <param name="Seconds">How long; without it until it is ended.</param>
    public sealed record ShowRequest(
        string? Extension, Dictionary<string, JsonElement>? Config, string[]? Cameras, string? Image, string? Title, double? Seconds);

    public static void MapShowEndpoints(this WebApplication app)
    {
        var shows = app.Services.GetRequiredService<ShowService>();

        app.MapGet("/api/show", () => ApiResponse.Ok(new { show = shows.Current }));

        app.MapPost("/api/show", async (ShowRequest body) =>
        {
            try
            {
                if (body.Seconds is <= 0 or > 7 * 24 * 3600) throw new ArgumentException("seconds: up to a week.");
                TimeSpan? duration = body.Seconds is { } s ? TimeSpan.FromSeconds(s) : null;
                var show = body switch
                {
                    { Extension.Length: > 0 } => await shows.ExtensionAsync(body.Extension,
                        body.Config, body.Title, duration),
                    { Cameras.Length: > 0 } => await shows.CameraAsync(body.Cameras, body.Title, duration),
                    { Image.Length: > 0 } => await shows.ImageAsync(body.Image, body.Title, duration),
                    _ => throw new ArgumentException("extension, cameras or image is needed.")
                };
                return ApiResponse.Ok(new { show });
            }
            catch (ExtensionSettingsException ex)
            {
                return ApiResponse.Fail(ex.Message, ex.Errors);
            }
            catch (Exception ex)
            {
                return ApiResponse.Error(ex);
            }
        });

        app.MapDelete("/api/show", async () => ApiResponse.Ok(new { ended = await shows.EndAsync() }));
    }
}
