using System.Net;
using Microsoft.AspNetCore.Http.Features;
using PixPlane;
using PixTone;
using verpixeld.Configuration;
using verpixeld.Hardware;
using verpixeld.WebApi;

namespace verpixeld.Walls;

/// <summary>
///     The list of walls (<c>/api/walls</c>) and the way to each extra one: <c>/wall/{id}/…</c> is passed on to its
///     process, page, API and streams alike.
/// </summary>
[LogTag("WALLS")]
public static class WallEndpoints
{
    private static readonly HttpMessageInvoker Client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectTimeout = TimeSpan.FromSeconds(3)
    });

    // Connection headers belong to one hop; the length of a chunked answer is not known here.
    private static readonly HashSet<string> HopHeaders = new(StringComparer.OrdinalIgnoreCase)
        { "Connection", "Keep-Alive", "Transfer-Encoding", "Upgrade", "Proxy-Connection", "TE", "Trailer", "Host", WallProcess.AddressHeader };

    public sealed record WallRequest(string? Name, string? Host);

    public static void MapWallEndpoints(this WebApplication app)
    {
        if (WallScope.Managed) return;
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WallEndpoints));
        var store = app.Services.GetRequiredService<WallStore>();
        var host = app.Services.GetRequiredService<WallHostService>();
        var output = app.Services.GetRequiredService<OutputRuntime>();

        app.MapGet("/api/walls", () => ApiResponse.Ok(new
        {
            mainName = store.MainName,
            walls = store.All.Select(w =>
            {
                var (state, memory, restarts) = host.StatusOf(w.Id);
                return new { id = w.Id, name = w.Name, state, memoryMb = memory, restarts, hosts = store.HostsOf(w.Id) };
            })
        }));

        app.MapPost("/api/walls", (WallRequest body) => Guard(async () =>
        {
            var address = body.Host?.Trim() ?? "";
            NetworkPanelTarget? panel = null;
            if (address.Length > 0)
            {
                var found = await PanelDiscovery.QueryStatusAsync(address) ??
                            throw new ArgumentException($"No panel answers at {address}.");
                if (InUse(found.Host) is { } user) throw new ArgumentException($"{found.Host} already belongs to '{user}'.");
                panel = new NetworkPanelTarget { Host = address, Port = found.UdpPort, PanelId = found.Id };
                panel.Adopt(found);
            }

            var sound = panel != null && await AudioDiscovery.QueryStatusAsync(panel.Host) != null;
            var wall = store.Add(body.Name ?? "", panel, app.Configuration, sound);
            host.Start(wall);
            log.LogInformation("added '{Name}' ({Id})", wall.Name, wall.Id);
            return ApiResponse.Ok(wall);
        }));

        app.MapPut("/api/walls/{id}", (string id, WallRequest body) => Guard(async () =>
        {
            if (id == "main")
            {
                store.RenameMain(body.Name ?? "");
                return ApiResponse.Ok(new { name = store.MainName });
            }

            var wall = store.Rename(id, body.Name ?? "");
            await host.RestartAsync(wall);   // Home Assistant knows it by its name
            return ApiResponse.Ok(wall);
        }));

        app.MapPost("/api/walls/{id}/restart", (string id) => Guard(async () =>
        {
            await host.RestartAsync(store.All.FirstOrDefault(w => w.Id == id) ?? throw new KeyNotFoundException($"No wall '{id}'."));
            return ApiResponse.Ok("Restarting");
        }));

        app.MapDelete("/api/walls/{id}", (string id) => Guard(async () =>
        {
            if (store.All.All(w => w.Id != id)) throw new KeyNotFoundException($"No wall '{id}'.");
            await host.StopAsync(id);
            var kept = store.Remove(id);
            log.LogInformation("removed '{Id}', its files are in {Folder}", id, kept);
            return ApiResponse.Ok(new { kept });
        }));

        app.Map("/wall/{id}/{**rest}", (HttpContext context, string id) =>
        {
            var target = context.Features.Get<IHttpRequestFeature>()!.RawTarget;
            var prefix = $"/wall/{id}";
            if (target.Length == prefix.Length || target[prefix.Length] == '?')   // relative addresses need the slash
            {
                context.Response.Redirect(prefix + "/");
                return Task.CompletedTask;
            }

            return ForwardAsync(context, prefix, target[prefix.Length..], host.PortOf(id), store.All.Any(w => w.Id == id));
        });

        string? InUse(string address)
        {
            if (output.Mode == "network" && output.Network.StreamTargets().Any(p => Same(p.Host, address))) return store.MainName;
            return store.All.FirstOrDefault(w => store.HostsOf(w.Id).Any(h => Same(h, address)))?.Name;
        }
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException) { return ApiResponse.Fail(e.Message); }
        catch (Exception e) { return ApiResponse.Error(e); }
    }

    private static async Task ForwardAsync(HttpContext context, string prefix, string target, int? port, bool known)
    {
        var cancel = context.RequestAborted;
        if (port == null)
        {
            context.Response.StatusCode = known ? 503 : 404;
            if (known && HttpMethods.IsGet(context.Request.Method) && target == "/")
            {
                context.Response.ContentType = "text/html; charset=utf-8";
                await context.Response.WriteAsync(
                    "<!doctype html><meta charset=utf-8><meta http-equiv=refresh content=2><title>verpixeld</title>" +
                    "<body style='font:16px system-ui;background:#14161c;color:#ddd;display:grid;place-items:center;height:100vh;margin:0'>" +
                    "This wall is starting …", cancel);
                return;
            }
            await context.Response.WriteAsJsonAsync(new { success = false, error = known ? "This wall is starting." : "No such wall." }, cancel);
            return;
        }

        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), $"http://127.0.0.1:{port}{target}");
        if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
            request.Content = new StreamContent(context.Request.Body);
        foreach (var (key, value) in context.Request.Headers)
            if (!HopHeaders.Contains(key) && !request.Headers.TryAddWithoutValidation(key, value.ToArray()))
                request.Content?.Headers.TryAddWithoutValidation(key, value.ToArray());
        request.Headers.TryAddWithoutValidation(WallProcess.AddressHeader, $"{context.Request.Scheme}://{context.Request.Host}{prefix}");

        try
        {
            using var answer = await Client.SendAsync(request, cancel);
            context.Response.StatusCode = (int)answer.StatusCode;
            foreach (var (key, value) in answer.Headers.Concat(answer.Content.Headers))
                if (!HopHeaders.Contains(key))
                    context.Response.Headers[key] = value.ToArray();

            // Streams (preview, events) have to arrive piece by piece.
            context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            await using var body = await answer.Content.ReadAsStreamAsync(cancel);
            var buffer = new byte[32 * 1024];
            int n;
            while ((n = await body.ReadAsync(buffer, cancel)) > 0)
            {
                await context.Response.Body.WriteAsync(buffer.AsMemory(0, n), cancel);
                await context.Response.Body.FlushAsync(cancel);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // the browser closed the connection
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            if (context.Response.HasStarted) context.Abort();
            else
            {
                context.Response.Clear();
                context.Response.StatusCode = 502;
                await context.Response.WriteAsJsonAsync(new { success = false, error = "This wall does not answer." }, CancellationToken.None);
            }
        }
    }
}
