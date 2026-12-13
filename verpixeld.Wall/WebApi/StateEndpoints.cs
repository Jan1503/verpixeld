using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using verpixeld.Services;

namespace verpixeld.WebApi;

/// <summary>
///     The state of this wall in one answer (<c>/api/state</c>) and as a stream of server-sent events
///     (<c>/api/state/events</c>): the whole state at the start and again whenever something changes.
/// </summary>
public static class StateEndpoints
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan SignOfLife = TimeSpan.FromSeconds(15);

    public static void MapStateEndpoints(this WebApplication app)
    {
        var states = app.Services.GetRequiredService<WallStateService>();
        var stopping = app.Lifetime.ApplicationStopping;

        app.MapGet("/api/state", () => ApiResponse.Ok(states.Read()));

        app.MapGet("/api/state/events", async (HttpContext context) =>
        {
            // An open stream must not hold up the end of the program.
            using var ends = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
            var cancel = ends.Token;
            context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            context.Response.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = "no-cache";
            try
            {
                WallState? sent = null;
                string? known = null;
                var last = DateTime.UtcNow;
                while (true)
                {
                    var now = states.Read();
                    var key = WithoutPosition(now);
                    if (key != known || Jumped(sent!.Media, now.Media))
                    {
                        (sent, known, last) = (now, key, DateTime.UtcNow);
                        await context.Response.WriteAsync($"data: {JsonSerializer.Serialize(now, Json)}\n\n", cancel);
                        await context.Response.Body.FlushAsync(cancel);
                    }
                    else if (DateTime.UtcNow - last > SignOfLife)
                    {
                        last = DateTime.UtcNow;
                        await context.Response.WriteAsync(": still here\n\n", cancel);
                        await context.Response.Body.FlushAsync(cancel);
                    }
                    await Task.Delay(Look, cancel);
                }
            }
            catch (OperationCanceledException) { /* the listener left, or the program ends */ }
        });
    }

    private static string WithoutPosition(WallState state) =>
        JsonSerializer.Serialize(state with { Media = state.Media with { Position = null, PositionAt = null } }, Json);

    /// <summary>The position goes on by itself; only a jump is news.</summary>
    internal static bool Jumped(WallState.MediaState before, WallState.MediaState now)
    {
        if (before is not { Position: { } from, PositionAt: { } at } || now is not { Position: { } to, PositionAt: { } then}) return false;
        var expected = from + (before.State == "playing" ? (then - at).TotalSeconds : 0);
        return Math.Abs(to - expected) > 2;
    }
}
