using System.Text.Json.Nodes;

namespace verpixeld.Orchestrator;

/// <summary>GET /health: the walls' own reports and the worst of them as the answer for the whole.</summary>
public static class HealthEndpoint
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly string[] Order = ["Healthy", "Degraded", "Unhealthy"];

    public static void MapHealth(this WebApplication app, WallStore store, WallProcesses processes) => app.MapGet("/health", async () =>
    {
        var walls = await Task.WhenAll(store.All.Select(w => AskAsync(w, processes)));
        var status = Worst(walls.Select(w => w.Status));
        return Results.Json(new { status, walls = walls.Select(w => new { id = w.Wall.Id, name = w.Wall.Name, status = w.Status, report = w.Report }) },
            statusCode: status == "Unhealthy" ? 503 : 200);
    });

    internal static string Worst(IEnumerable<string> all) =>
        Order[all.Select(s => Array.IndexOf(Order, s) is >= 0 and var at ? at : Order.Length - 1).DefaultIfEmpty(0).Max()];

    private static async Task<(Wall Wall, string Status, JsonNode? Report)> AskAsync(Wall wall, WallProcesses processes)
    {
        var state = processes.StatusOf(wall.Id).State;
        if (processes.PortOf(wall.Id) is not { } port) return (wall, state == "failing" ? "Unhealthy" : "Degraded", null);
        try
        {
            using var answer = await Http.GetAsync($"http://127.0.0.1:{port}/health");
            var report = JsonNode.Parse(await answer.Content.ReadAsStringAsync());
            return (wall, report?["status"]?.ToString() ?? "Unhealthy", report);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            return (wall, "Unhealthy", null);
        }
    }
}
