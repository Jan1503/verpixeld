using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using verpixeld.Common;

namespace verpixeld.Tests;

/// <summary>Home Assistant refuses a command whose id is not higher than the one before ("id_reuse").</summary>
public class HomeAssistantCommandOrderTests
{
    [Fact]
    public async Task Commands_after_connecting_have_rising_ids()
    {
        var ids = new List<int>();
        var enough = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.UseWebSockets();
        app.Map("/api/websocket", async context =>
        {
            using var ws = await context.WebSockets.AcceptWebSocketAsync();
            await Send(ws, """{"type":"auth_required"}""");
            await Receive(ws);
            await Send(ws, """{"type":"auth_ok"}""");
            while (await Receive(ws) is { } message)
            {
                using var doc = JsonDocument.Parse(message);
                ids.Add(doc.RootElement.GetProperty("id").GetInt32());
                if (ids.Count == 9) enough.TrySetResult();   // states, events, notifications, 4 registries, 2 topics
            }
        });
        await app.StartAsync();

        var options = new HomeAssistantOptions { Enabled = true, BaseUrl = app.Urls.First(), Token = "test" };
        var service = new HomeAssistantService(options, ["wall/#", "audio/#"], NullLogger<HomeAssistantService>.Instance);
        service.Start();
        try
        {
            await enough.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            service.Stop();
        }

        var first = ids.Take(9).ToList();
        Assert.Equal(first.Distinct().Order(), first);
    }

    private static Task Send(WebSocket ws, string text) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<string?> Receive(WebSocket ws)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            var result = await ws.ReceiveAsync(buffer, CancellationToken.None);
            return result.MessageType == WebSocketMessageType.Close ? null : Encoding.UTF8.GetString(buffer, 0, result.Count);
        }
        catch (WebSocketException)
        {
            return null;
        }
    }
}
