using verpixeld.MediaPlayer;
using verpixeld.Services;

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
        var search = app.Services.GetRequiredService<MusicSearchService>();
        var group = app.MapGroup("/api/music/queue");

        group.MapGet("", () => Results.Json(new ApiResponse<object>(true, queue.Snapshot())));

        group.MapPost("", async (MusicQueueAddRequest r) =>
        {
            if (string.IsNullOrWhiteSpace(r.Url) && !string.IsNullOrWhiteSpace(r.Query))
            {
                if (await search.SearchAndGetUrlAsync(r.Query) is not { } found)
                    return ApiResponse.Fail($"No results found for \"{r.Query}\"");
                r = r with { Id = found.Id, Url = found.Url, Title = found.Title, Artist = found.Artist };
            }
            if (!Uri.TryCreate(r.Url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
                return ApiResponse.Fail("url (http or https) or query is required");
            var where = r.Where is "now" or "next" ? r.Where : "last";
            await queue.AddAsync(new MusicQueueService.Item(r.Id ?? "", address.AbsoluteUri, r.Title ?? "Unknown", r.Artist ?? "",
                r.Duration, r.Sound), where);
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

/// <param name="Url">What to play: YouTube, or a file.</param>
/// <param name="Query">Instead of an address: the best hit of the music search.</param>
/// <param name="Where">now, next or last.</param>
/// <param name="Sound">Without a picture.</param>
public record MusicQueueAddRequest(string? Url = null, string? Id = null, string? Title = null, string? Artist = null,
    string? Duration = null, string? Where = null, string? Query = null, bool Sound = false);
