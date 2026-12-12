namespace verpixeld.WebApi;

public static class UtilityEndpoints
{
    /// <summary>
    ///     Maps utility endpoints (test, GC)
    /// </summary>
    public static WebApplication MapUtilityEndpoints(this WebApplication app)
    {
        // Answers as soon as the wall listens; the orchestrator waits for it.
        app.MapGet("/test", () => Results.Text("HTTPS is working!"));

        // GC endpoint
        app.MapPost("/api/gc/run", () =>
        {
            var before = GC.GetTotalMemory(false) / 1024 / 1024;
            GC.Collect(2, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            var after = GC.GetTotalMemory(true) / 1024 / 1024;

            return Results.Json(new { success = true, data = new { beforeMb = before, afterMb = after } });
        });

        return app;
    }
}
