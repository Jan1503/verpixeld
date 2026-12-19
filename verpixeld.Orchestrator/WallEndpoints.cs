using Microsoft.AspNetCore.Http.Features;
using PixPlane;
using PixTone;

namespace verpixeld.Orchestrator;

/// <summary>
///     The list of walls (<c>/api/walls</c>) and the way to them: <c>/wall/{id}/…</c> goes to that wall, and what
///     nobody here answers goes to the default wall, so programs that know no walls keep working.
/// </summary>
[LogTag("WALLS")]
public static class WallEndpoints
{
    public sealed record WallRequest(string? Name, string? Host);

    public static void MapWallEndpoints(this WebApplication app, WallStore store, WallProcesses processes, PanelStore panels, PanelLender lender)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WallEndpoints));

        app.MapGet("/api/walls", () => ApiResponse.Ok(new
        {
            host = new { id = store.HostId, version = HostVersion.Text, api = HostVersion.Api },
            inContainer = InstallPaths.RunningInContainer(),   // decides what a restart from here means
            walls = store.All.Select(w =>
            {
                var (state, status, memory, restarts) = processes.StatusOf(w.Id);
                return new
                {
                    id = w.Id, name = w.Name, @default = w.Id == store.Default?.Id, state, memoryMb = memory, restarts,
                    width = status?.Width, height = status?.Height, fps = status?.Fps, output = status?.Output,
                    light = status?.Light,
                    hosts = status?.Hosts ?? []
                };
            })
        }));

        // LED panels in the network, also from a container: see SearchNear. With an address only that one is asked.
        app.MapGet("/api/walls/panels", (HttpContext context, string? address) => Guard(async () =>
        {
            IReadOnlyList<PanelAnnouncement> found;
            if (string.IsNullOrWhiteSpace(address))
                found = await PanelDiscovery.ScanAsync(TimeSpan.FromSeconds(2.5), near: SearchNear(context), ct: context.RequestAborted);
            else
                found = await PanelDiscovery.QueryStatusAsync(address.Trim(), ct: context.RequestAborted) is { } one ? [one] : [];
            return ApiResponse.Ok(found.Select(p => new
            {
                id = p.Id, name = p.DisplayName, host = p.Host, port = p.UdpPort, webPort = p.WebPort,
                width = p.Width, height = p.Height, colorBits = p.ColorBits, rgb = p.Rgb, version = p.Version,
                usedBy = UserOf(p.Host)?.Id, usedByName = UserOf(p.Host)?.Name
            }));
        }));

        app.MapPost("/api/walls", (WallRequest body) => Guard(async () =>
        {
            var address = body.Host?.Trim() ?? "";
            PanelAnnouncement? panel = null;
            if (address.Length > 0)
            {
                panel = await PanelDiscovery.QueryStatusAsync(address) ??
                        throw new ArgumentException($"No panel answers at {address}.");
                if (InUse(panel.Host) is { } user) throw new ArgumentException($"{panel.Host} already belongs to '{user}'.");
            }

            var sound = panel != null && await AudioDiscovery.QueryStatusAsync(panel.Host) != null;
            var wall = store.Add(body.Name ?? "", panel);
            if (sound) panels.Add(panel!.Host, wall.Id, sound: true);   // a receiver with a sound card
            processes.Start(wall);
            log.LogInformation("added '{Name}' ({Id})", wall.Name, wall.Id);
            return ApiResponse.Ok(new { id = wall.Id, name = wall.Name });
        }));

        app.MapPost("/api/walls/light", (WallLight light) => Guard(async () =>
        {
            CheckLight(light);
            var silent = await processes.LightAsync(light);
            log.LogInformation("all walls: {Light}{Silent}", light, silent.Count == 0 ? "" : $", no answer from {string.Join(", ", silent)}");
            return ApiResponse.Ok(new { silent = silent.Select(id => store.Find(id)?.Name ?? id) });
        }));

        app.MapPost("/api/walls/{id}/light", (string id, WallLight light) => Guard(async () =>
        {
            CheckLight(light);
            var wall = store.Find(id) ?? throw new KeyNotFoundException($"No wall '{id}'.");
            if ((await processes.LightAsync(light, wall.Id)).Count > 0) throw new ArgumentException($"'{wall.Name}' does not answer.");
            log.LogInformation("{Id}: {Light}", wall.Id, light);
            return ApiResponse.Ok(processes.StatusOf(wall.Id).Status?.Light);
        }));

        app.MapPut("/api/walls/{id}", (string id, WallRequest body) => Guard(async () =>
        {
            var wall = store.Rename(id, body.Name ?? "");
            await processes.RestartAsync(wall);   // it is told its name when it starts
            return ApiResponse.Ok(new { id = wall.Id, name = wall.Name });
        }));

        app.MapPut("/api/walls/{id}/default", (string id) => Guard(async () =>
        {
            store.SetDefault(id);
            log.LogInformation("'{Id}' is the default wall now", id);
            await processes.ShareAsync();   // two walls swap their addresses
            return ApiResponse.Ok("Saved");
        }));

        app.MapPost("/api/walls/{id}/restart", (string id) => Guard(async () =>
        {
            await processes.RestartAsync(store.Find(id) ?? throw new KeyNotFoundException($"No wall '{id}'."));
            return ApiResponse.Ok("Restarting");
        }));

        app.MapDelete("/api/walls/{id}", (string id) => Guard(async () =>
        {
            if (store.Find(id) == null) throw new KeyNotFoundException($"No wall '{id}'.");
            await processes.StopAsync(id);
            var kept = store.Remove(id);
            panels.Forget(id, store.Default?.Id);
            log.LogInformation("removed '{Id}', its files are in {Folder}", id, kept);
            await processes.ShareAsync();   // another one may be the default now
            await lender.ApplyAsync();
            return ApiResponse.Ok(new { kept });
        }));

        var forwarder = new WallForwarder(processes);
        app.Map("/wall/{id}/{**rest}", (HttpContext context, string id) =>
        {
            var target = RawTarget(context);
            var rest = target.IndexOf('/', "/wall/".Length);
            return forwarder.SendAsync(context, store.Find(id), rest < 0 ? "/" : target[rest..]);
        });
        app.MapFallback("{**path}", context => forwarder.SendAsync(context, store.Default, RawTarget(context)));

        // Where panels may be: next to those we know, next to this host as the browser addresses it, and next to the
        // browser. From a container none of these networks can be seen, and broadcasts do not reach them.
        IEnumerable<string> SearchNear(HttpContext context) =>
            store.All.SelectMany(w => processes.StatusOf(w.Id).Status?.Hosts ?? [])
                .Concat(panels.Current.Panels.Select(p => p.Host))
                .Append(context.Request.Host.Host)
                .Append(Uri.TryCreate(store.Address, UriKind.Absolute, out var address) ? address.Host : "")
                .Append(context.Connection.RemoteIpAddress?.ToString() ?? "");

        string? InUse(string address) => UserOf(address)?.Name;

        Wall? UserOf(string address) => store.All.FirstOrDefault(w =>
            processes.StatusOf(w.Id).Status?.Hosts.Any(h => string.Equals(h.Trim(), address.Trim(), StringComparison.OrdinalIgnoreCase)) == true);
    }

    private static void CheckLight(WallLight light)
    {
        if (light is { On: null, Brightness: null, NightMode: null }) throw new ArgumentException("Say on, brightness or nightMode.");
        if (light.Brightness is < 1 or > 100) throw new ArgumentException("The brightness is 1 to 100.");
    }

    // As sent, so nothing in a path is decoded twice.
    private static string RawTarget(HttpContext context) => context.Features.Get<IHttpRequestFeature>()!.RawTarget;

    private static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (Exception e) when (e is ArgumentException or KeyNotFoundException) { return ApiResponse.Fail(e.Message); }
        catch (Exception e) { return ApiResponse.Error(e); }
    }
}
