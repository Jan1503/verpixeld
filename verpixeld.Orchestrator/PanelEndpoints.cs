namespace verpixeld.Orchestrator;

/// <summary>
///     The audio panels: which there are, which wall each one shows and whose sound it plays. <c>/api/panels</c>,
///     and the older <c>/api/audio/pixtone/panels</c> and <c>/api/audio/output</c>, where "enabled" and "audio" are
///     about the wall in the address (the default one without).
/// </summary>
[LogTag("PANELS")]
public static class PanelEndpoints
{
    public static void MapPanelEndpoints(this WebApplication app, PanelStore store, PanelLender lender, PanelWatch watch,
        WallStore walls, WallProcesses processes)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PanelEndpoints));
        var forwarder = new WallForwarder(processes);
        foreach (var prefix in (string[])["/api", "/wall/{wall}/api"])
        {
            var api = app.MapGroup(prefix);
            MapPanels(api.MapGroup("/panels"));
            MapOlder(api.MapGroup("/audio"));
        }

        void MapPanels(RouteGroupBuilder panels)
        {
            panels.MapGet("", (string? wall) => Answer(wall));

            // A panel names itself here, so it can change its wall without knowing its address.
            panels.MapPost("/{panel}/wall", (string panel, string id, string? wall) => Changed(wall, _ =>
            {
                var to = walls.Find(id) ?? throw new KeyNotFoundException($"No wall '{id}'.");
                var p = Known(panel);
                store.Update(p.Host, x => x with { Wall = to.Id, Enabled = true });
                log.LogInformation("{Panel} shows '{Wall}' now", Title(p), to.Name);
            }));

            panels.MapPost("/{panel}/sound", (string panel, string? id, string? wall) => Changed(wall, _ =>
            {
                var of = string.IsNullOrEmpty(id) ? null : walls.Find(id) ?? throw new KeyNotFoundException($"No wall '{id}'.");
                var p = Known(panel);
                store.Update(p.Host, x => x with { SoundWall = of?.Id, Enabled = x.Enabled || of != null });
                log.LogInformation("{Panel} plays {What}", Title(p), of == null ? "no sound" : $"the sound of '{of.Name}'");
            }));
        }

        void MapOlder(RouteGroupBuilder audio)
        {
            audio.MapGet("/pixtone/panels", (string? wall) => Answer(wall));
            audio.MapPost("/pixtone/panels", (string host, string? wall) => Changed(wall, w =>
            {
                store.Add(host, w.Id);
                log.LogInformation("Panel {Host} added to '{Wall}'", host, w.Name);
            }));
            audio.MapPost("/pixtone/panels/{host}", (string host, bool? enabled, bool? audio, int? width, bool? follow, string? wall) =>
                Changed(wall, w => store.Update(Known(host).Host, p =>
                {
                    var on = audio == true || (enabled ?? p.Enabled);   // sound needs the panel
                    return p with
                    {
                        Enabled = on,
                        SoundWall = !on ? null : audio == true ? w.Id : audio == false && p.SoundWall == w.Id ? null : p.SoundWall,
                        PreviewWidth = width is { } px ? PanelWidths.NormalizeSetting(px) : p.PreviewWidth,
                        FollowsWall = follow ?? p.FollowsWall
                    };
                })));
            audio.MapDelete("/pixtone/panels/{host}", (string host, string? wall) => Changed(wall, _ =>
            {
                store.Remove(Known(host).Host);
                log.LogInformation("Panel {Host} removed", host);
            }));

            audio.MapPost("/pixtone/preview", (bool on, string? wall) => Changed(wall, _ => store.SetPicture(p => p with { On = on })));
            audio.MapPost("/pixtone/preview-fps", (int fps, string? wall) =>
                Changed(wall, _ => store.SetPicture(p => p with { Fps = Math.Clamp(fps, 1, 30) })));
            audio.MapPost("/pixtone/preview-fill", (bool on, string? wall) => Changed(wall, _ => store.SetPicture(p => p with { Fill = on })));

            // A panel as the output belongs here, a sound card to the wall.
            audio.MapPost("/output", async (HttpContext context, string? sinkName, string? wall) =>
            {
                if (WallOf(wall) is not { } w) return NoWall(wall);
                if (sinkName is { } name && (name.StartsWith("pixtone:", StringComparison.OrdinalIgnoreCase) ||
                                             name.StartsWith("vap1:", StringComparison.OrdinalIgnoreCase)))
                {
                    var host = name[(name.IndexOf(':') + 1)..];
                    return await Changed(wall, _ => store.PlayOnlyOn(host, w.Id));
                }
                if (!string.IsNullOrWhiteSpace(sinkName))
                {
                    store.Silence(w.Id);
                    await lender.ApplyAsync();
                }
                await forwarder.SendAsync(context, w, "/api/audio/output" + context.Request.QueryString);
                return Results.Empty;
            });
        }

        // A new panel's name is on the page a little before it is saved.
        Panel Known(string panel) => store.Find(panel) ??
                                     store.Current.Panels.FirstOrDefault(p => PanelStore.SameName(watch.ReportOf(p)?.Name, panel)) ??
                                     throw new KeyNotFoundException("unknown panel");

        Wall? WallOf(string? id) => id == null ? walls.Default : walls.Find(id);

        // Answers when the walls have what they should: whoever asks next gets the new state.
        async Task<IResult> Changed(string? wall, Action<Wall> change)
        {
            if (WallOf(wall) is not { } w) return NoWall(wall);
            try
            {
                change(w);
            }
            catch (Exception e) when (e is ArgumentException or KeyNotFoundException)
            {
                return Results.Json(new { success = false, error = e.Message });
            }
            await lender.ApplyAsync();
            return Answer(wall);
        }

        IResult Answer(string? wall) => WallOf(wall) is not { } w ? NoWall(wall) : Results.Json(new
        {
            success = true,
            data = store.Current.Panels.Select(p => View(p, w)),
            picture = store.Current.Picture,
            walls = walls.All.Select(x => new { id = x.Id, name = x.Name })
        });

        object View(Panel p, Wall of)
        {
            var r = p.Enabled ? watch.ReportOf(p) : null;
            return new
            {
                host = p.Host, enabled = p.Enabled, audio = p.SoundWall == of.Id, wall = p.Wall, soundWall = p.SoundWall,
                shows = lender.ControlledBy(p.Host),   // another one than "wall" while that is down
                previewWidth = p.PreviewWidth, followsWall = p.FollowsWall,
                online = r?.Online ?? false, name = r is { Name.Length: > 0 } ? r.Name : p.Name, version = r?.Version ?? "",
                primary = r is { Primary: true } && p.SoundWall == of.Id, type = r?.Type ?? "panel", screen = r?.Screen ?? 2, jpeg = r?.Jpeg ?? false,
                width = r?.Width ?? 480, link = r?.Link ?? "", rssi = r?.Rssi ?? 0, uptime = r?.Uptime ?? -1,
                latencyMs = r?.LatencyMs ?? 0, webPort = r?.WebPort ?? PixTone.PixToneProtocol.WebPort, lastSeenSeconds = r?.LastSeenSeconds
            };
        }
    }

    private static IResult NoWall(string? id) => Results.Json(new { success = false, error = $"No wall '{id}'." }, statusCode: 404);

    private static string Title(Panel p) => p.Name.Length > 0 ? p.Name : p.Host;
}
