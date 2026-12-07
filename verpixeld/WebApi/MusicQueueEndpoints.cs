using verpixeld.MediaPlayer;

namespace verpixeld.WebApi;

/// <summary>
///     The shared music queue (<see cref="MusicQueueService" />) for the panels and the web UI:
///     GET /api/music/queue, POST /api/music/queue (add), DELETE /api/music/queue/{index},
///     POST /api/music/queue/clear | skip | video?on=true.
/// </summary>
public static class MusicQueueEndpoints
{
    public static void MapMusicQueueEndpoints(this WebApplication app)
    {
        var queue = app.Services.GetRequiredService<MusicQueueService>();
        var group = app.MapGroup("/api/music/queue");

        group.MapGet("", () => Results.Json(new ApiResponse<object>(true, queue.Snapshot())));

        group.MapPost("", async (MusicQueueAddRequest r) =>
        {
            if (string.IsNullOrWhiteSpace(r.Url))
                return Results.Json(new ApiResponse<object>(false, Error: "url is required"));
            var where = r.Where is "now" or "next" ? r.Where : "last";
            await queue.AddAsync(new MusicQueueService.Item(r.Id ?? "", r.Url, r.Title ?? "Unknown", r.Artist ?? "",
                r.Duration), where);
            return Results.Json(new ApiResponse<object>(true, queue.Snapshot()));
        });

        group.MapDelete("/{index:int}", (int index) =>
        {
            queue.Remove(index);
            return Results.Json(new ApiResponse<object>(true, queue.Snapshot()));
        });

        group.MapPost("/clear", () =>
        {
            queue.Clear();
            return Results.Json(new ApiResponse<object>(true, queue.Snapshot()));
        });

        group.MapPost("/skip", async () =>
        {
            await queue.SkipAsync();
            return Results.Json(new ApiResponse<object>(true, queue.Snapshot()));
        });

        group.MapPost("/video", async (bool on) =>
        {
            await queue.SetVideoAsync(on);
            return Results.Json(new ApiResponse<object>(true, queue.Snapshot()));
        });
    }
}

public record MusicQueueAddRequest(string Url, string? Id = null, string? Title = null, string? Artist = null,
    string? Duration = null, string? Where = null);
