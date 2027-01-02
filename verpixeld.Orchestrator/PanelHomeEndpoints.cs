
namespace verpixeld.Orchestrator;

/// <summary>
///     Home Assistant for the touch panels (<see cref="PanelHomeService" />): flat, small answers
///     ({ success, message, ... }) that the panel reads with cJSON.
/// </summary>
public static class PanelHomeEndpoints
{
    public sealed record ActBody(string? Id, string? Op, double? Value);

    public sealed record FavBody(string? Id, bool On);

    public sealed record DoorSettingsBody(List<string>? Cameras, string? Opener);

    public static void MapPanelHomeEndpoints(this WebApplication app)
    {
        // A panel asks at the address of the wall it shows; the answer is the same at each.
        Map(app, app.MapGroup("/api/panel/home"));
        Map(app, app.MapGroup("/wall/{wall}/api/panel/home"));
    }

    private static void Map(WebApplication app, RouteGroupBuilder group)
    {
        var home = app.Services.GetRequiredService<PanelHomeService>();
        var ha = app.Services.GetRequiredService<HomeAssistantService>();

        group.MapGet("", () => Results.Json(new
        {
            success = true,
            connected = home.Connected,
            favorites = home.Favorites().Count,
            areas = home.Areas().Select(a => new { id = a.Id, name = a.Name, floor = a.Floor })
        }));

        group.MapGet("/area", (string? id) =>
        {
            var page = home.Area(string.IsNullOrWhiteSpace(id) ? PanelHomeService.FavoritesArea : id);
            if (page == null) return Results.Json(new { success = false, message = "Room not found" });
            return Results.Json(new
            {
                success = true,
                id = page.Id,
                name = page.Name,
                climate = page.Climate,
                tiles = page.Tiles.Select(t => new
                {
                    id = t.Id, name = t.Name, kind = t.Kind, state = t.State, on = t.On, level = t.Level,
                    avail = t.Available, value = t.Value ?? "", fav = t.Favorite, icon = t.Icon
                })
            });
        });

        group.MapPost("/act", async (ActBody body) =>
        {
            if (string.IsNullOrWhiteSpace(body.Id) || string.IsNullOrWhiteSpace(body.Op))
                return Results.Json(new { success = false, message = "id and op are needed" });
            var why = await home.ActAsync(body.Id, body.Op, body.Value);
            return Results.Json(new { success = why == null, message = why });
        });

        group.MapPost("/fav", (FavBody body) =>
        {
            if (string.IsNullOrWhiteSpace(body.Id)) return Results.Json(new { success = false, message = "id is needed" });
            home.SetFavorite(body.Id, body.On);
            return Results.Json(new { success = true });
        });

        group.MapGet("/alert", () =>
        {
            var a = home.Alert();
            return Results.Json(new
            {
                success = true, id = a.Id, kind = a.Kind, text = a.Text, cameras = a.Cameras, canOpen = a.CanOpen,
                doorCameras = home.DoorCameras(), doorOpener = home.DoorOpener()
            });
        });

        group.MapPost("/alert/dismiss", () =>
        {
            home.DismissRing();
            return Results.Json(new { success = true });
        });

        // A test alert for 20 s: kind=ring or kind=smoke. A test ring cannot open the door.
        group.MapPost("/alert/test", (string? kind) =>
        {
            home.Test(kind == "smoke" ? "smoke" : "ring");
            return Results.Json(new { success = true });
        });

        // The door at any time: its cameras and when it last rang.
        group.MapGet("/door", () => Results.Json(new
        {
            success = true,
            cameras = home.DoorCameras().Select(c => new { id = c, name = home.CameraName(c) }),
            lastRing = home.LastRing()?.ToUnixTimeSeconds() ?? 0,
            now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            // the rings with a camera picture, newest first (ring.jpg?t=)
            rings = home.Rings.List().Select(t => new { t, at = DoorRings.Label(t) })
        }));

        // A ring's picture at w x h (cut to fill), a baseline JPEG.
        group.MapGet("/door/ring.jpg", (long t, int? w, int? h) =>
        {
            var raw = home.Rings.Read(t);
            var jpeg = raw == null ? null : PanelJpeg.Encode(raw, Math.Clamp(w ?? 320, 32, 1280), Math.Clamp(h ?? 180, 32, 800), true, enlarge: true);
            return jpeg == null ? Results.NotFound() : Results.File(jpeg, "image/jpeg");
        });

        // Every HA camera, for choosing the door's cameras on a panel.
        group.MapGet("/cameras", () => Results.Json(new
        {
            success = true,
            chosen = home.DoorCameras(),
            cameras = ha.States.All().Select(e => e.EntityId)
                .Where(x => x.StartsWith("camera.", StringComparison.Ordinal))
                .Select(x => new { id = x, name = home.CameraName(x) })
                .OrderBy(c => c.name, StringComparer.OrdinalIgnoreCase)
        }));

        // The door's cameras (up to two, side by side) and the opener; "" opener: automatic.
        group.MapPost("/door/settings", (DoorSettingsBody body) =>
        {
            home.Configure(body.Cameras, body.Opener);
            return Results.Json(new { success = true, cameras = home.DoorCameras(), opener = home.DoorOpener() });
        });

        group.MapGet("/detectors", () => Results.Json(new
        {
            success = true,
            detectors = home.Detectors().Select(d => new
            {
                id = d.Id, name = d.Name, room = d.Room, kind = d.Kind, alarm = d.Alarm, avail = d.Available,
                battery = d.Battery, notes = string.Join(", ", d.Notes)
            })
        }));

        group.MapGet("/door.jpg", async (int? i, int? w, int? h, CancellationToken ct) =>
        {
            var jpeg = await home.DoorPictureAsync(i ?? 0, w ?? 960, h ?? 540, ct);
            return jpeg == null ? Results.NotFound() : Results.File(jpeg, "image/jpeg");
        });

        group.MapPost("/door/open", async () =>
        {
            var why = await home.OpenDoorAsync();
            return Results.Json(new { success = why == null, message = why });
        });
    }
}
