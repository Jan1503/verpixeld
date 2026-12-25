using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace verpixeld.Tests.Baseline;

/// <summary>
///     A small Home Assistant on a free loopback port: login, states, history and the websocket commands
///     verpixeld uses. Keeps every MQTT message it was asked to publish.
/// </summary>
internal sealed class FakeHomeAssistant : IAsyncDisposable
{
    public const string Token = "test-token";

    private readonly WebApplication _app;
    private volatile WebSocket? _socket;
    private readonly SemaphoreSlim _send = new(1, 1);

    public ConcurrentQueue<(string Topic, string Payload)> Published { get; } = new();
    public ConcurrentQueue<string> Subscribed { get; } = new();
    public int Connections;

    /// <summary>The answer to get_states.</summary>
    public JsonArray States { get; } = [];

    /// <summary>The answer to the history request, as [[...]].</summary>
    public string History { get; set; } = "[]";

    /// <summary>The cards by the path of the dashboard; the default one has an empty path.</summary>
    public ConcurrentDictionary<string, JsonObject> Dashboards { get; } = new();

    /// <summary>The answer to the forecast of every weather entity.</summary>
    public JsonArray Forecast { get; } = [];

    /// <summary>The answer to the list of registry entries.</summary>
    public JsonArray Entities { get; } = [];

    /// <summary>The answer to the list of rooms.</summary>
    public JsonArray Areas { get; } = [];

    /// <summary>The answer to the list of floors.</summary>
    public JsonArray Floors { get; } = [];

    /// <summary>The settings of the energy dashboard; null if it was never set up.</summary>
    public JsonObject? Energy { get; set; }

    /// <summary>The error code of "energy/get_prefs" without <see cref="Energy" />: "not_found" as Home Assistant says when it was never set up.</summary>
    public string EnergyError { get; set; } = "not_found";

    /// <summary>Rows by statistic, by period ("5minute" or "hour").</summary>
    public ConcurrentDictionary<string, JsonObject> Statistics { get; } = new();

    public string Url { get; private set; } = "";

    private FakeHomeAssistant()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.UseWebSockets();
        _app.Map("/api/websocket", async (HttpContext context) =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            await ServeAsync(socket);
        });
        _app.MapGet("/api/history/period/{start}", () => Results.Text(History, "application/json"));
    }

    public static async Task<FakeHomeAssistant> StartAsync()
    {
        var fake = new FakeHomeAssistant();
        await fake._app.StartAsync();
        fake.Url = fake._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return fake;
    }

    public static JsonObject State(string id, string state, params (string Key, JsonNode? Value)[] attributes) => new()
    {
        ["entity_id"] = id,
        ["state"] = state,
        ["attributes"] = new JsonObject(attributes.Select(a => KeyValuePair.Create(a.Key, a.Value)))
    };

    /// <summary>Sends an event, as Home Assistant does after subscribe_events and the other subscriptions.</summary>
    public Task SendEventAsync(JsonObject e) => SendAsync(new JsonObject { ["id"] = 2, ["type"] = "event", ["event"] = e });

    public Task ChangeStateAsync(JsonObject state, string? old = null) => SendEventAsync(new JsonObject
    {
        ["event_type"] = "state_changed",
        ["data"] = new JsonObject
        {
            ["new_state"] = state,
            ["old_state"] = old == null ? null : new JsonObject { ["state"] = old }
        }
    });

    /// <summary>Answers nothing any more but keeps its connections open, as a computer that froze does.</summary>
    public volatile bool Silent;

    /// <summary>Ends the connection without a goodbye, as a restart does.</summary>
    public void Drop() => _socket?.Abort();

    /// <param name="to">Who asked; events go to the latest connection.</param>
    private async Task SendAsync(JsonObject message, WebSocket? to = null)
    {
        if (Silent || (to ?? _socket) is not { } socket) return;
        await _send.WaitAsync();
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, default);
        }
        finally
        {
            _send.Release();
        }
    }

    private async Task ServeAsync(WebSocket socket)
    {
        _socket = socket;
        try
        {
            await SendAsync(new JsonObject { ["type"] = "auth_required" }, socket);
            var login = await ReceiveAsync(socket);
            if ((string?)login?["access_token"] != Token)
            {
                await SendAsync(new JsonObject { ["type"] = "auth_invalid" }, socket);
                return;
            }
            await SendAsync(new JsonObject { ["type"] = "auth_ok" }, socket);
            Interlocked.Increment(ref Connections);
            while (await ReceiveAsync(socket) is { } command) await AnswerAsync(command, socket);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
        {
            // the client is gone
        }
    }

    private async Task AnswerAsync(JsonObject command, WebSocket socket)
    {
        var id = (int)command["id"]!;
        var type = (string)command["type"]!;
        if (type == "ping")
        {
            await SendAsync(new JsonObject { ["id"] = id, ["type"] = "pong" }, socket);
            return;
        }

        if (type == "mqtt/subscribe") Subscribed.Enqueue((string)command["topic"]!);
        if (type == "call_service" && (string?)command["domain"] == "mqtt")
            Published.Enqueue(((string)command["service_data"]!["topic"]!, (string)command["service_data"]!["payload"]!));
        if (type == "lovelace/config" && !Dashboards.ContainsKey((string?)command["url_path"] ?? "") || type == "energy/get_prefs" && Energy == null)
        {
            await SendAsync(new JsonObject { ["id"] = id, ["type"] = "result", ["success"] = false,
                ["error"] = new JsonObject { ["code"] = type == "energy/get_prefs" ? EnergyError : "config_not_found", ["message"] = "No config found." } }, socket);
            return;
        }
        await SendAsync(new JsonObject
        {
            ["id"] = id,
            ["type"] = "result",
            ["success"] = true,
            ["result"] = type switch
            {
                "get_states" => States.DeepClone(),
                "get_config" => new JsonObject { ["language"] = "de" },
                "lovelace/config" => Dashboards[(string?)command["url_path"] ?? ""].DeepClone(),
                "lovelace/dashboards/list" => new JsonArray(Dashboards.Keys.Where(k => k.Length > 0)
                    .Select(k => (JsonNode)new JsonObject { ["url_path"] = k, ["title"] = "The " + k }).ToArray()),
                "config/entity_registry/list" => Entities.DeepClone(),
                "config/area_registry/list" => Areas.DeepClone(),
                "config/floor_registry/list" => Floors.DeepClone(),
                "energy/get_prefs" => Energy!.DeepClone(),
                "recorder/statistics_during_period" => new JsonObject((Statistics.GetValueOrDefault((string)command["period"]!) ?? [])
                    .Where(s => command["statistic_ids"]!.AsArray().Any(id => (string?)id == s.Key)).Select(s => KeyValuePair.Create(s.Key, s.Value?.DeepClone()))),
                "call_service" when (string?)command["service"] == "get_forecasts" => new JsonObject { ["response"] =
                    new JsonObject { [(string)command["target"]!["entity_id"]!] = new JsonObject { ["forecast"] = Forecast.DeepClone() } } },
                _ => type.EndsWith("/list", StringComparison.Ordinal) ? new JsonArray() : null
            }
        }, socket);
    }

    private static async Task<JsonObject?> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        WebSocketReceiveResult part;
        do
        {
            part = await socket.ReceiveAsync(buffer, default);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            message.Write(buffer, 0, part.Count);
        } while (!part.EndOfMessage);
        return JsonNode.Parse(message.ToArray())!.AsObject();
    }

    public async ValueTask DisposeAsync()
    {
        Drop();
        await _app.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(2)).Token);
        await _app.DisposeAsync();
    }
}
