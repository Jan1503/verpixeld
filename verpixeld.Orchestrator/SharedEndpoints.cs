using System.Text.Json;

namespace verpixeld.Orchestrator;

/// <summary>
///     Changes to the settings all walls share. They answer under the address of a wall as well, so a page or a
///     panel need not know what belongs to whom. Reading, playing and browsing stay with the wall, which has been
///     told every change before the answer goes out.
/// </summary>
[LogTag("SHARED")]
public static class SharedEndpoints
{
    public sealed record HaRequest(bool? Enabled, string? BaseUrl, string? Token);

    public sealed record AiRequest(string? Provider, string? AzureEndpoint, string? AzureApiKey, string? AzureDeployment,
        string? AzureChatDeployment, string? AzureApiVersion, string? OpenAiApiKey, string? OpenAiModel);

    public sealed record ShareRequest(string? Name, string? Server, string? SharePath, string? Domain, string? Username,
        string? Password, bool? IsDefault);

    public sealed record StationRequest(string? Name, string? Url, string? Favicon, string? Homepage, string? Tags,
        string? Country, string? CountryCode, string? Language, string? Codec, int Bitrate, string? StationUuid);

    public sealed record OrderRequest(List<string>? Ids);

    public static void MapSharedEndpoints(this WebApplication app, SharedStore store, WallProcesses processes)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SharedEndpoints));
        foreach (var prefix in (string[])["/api", "/wall/{wall}/api"])
        {
            var api = app.MapGroup(prefix);
            MapAccess(api);
            MapShares(api.MapGroup("/network/shares"));
            MapStations(api.MapGroup("/radio"));
        }

        void MapAccess(RouteGroupBuilder api)
        {
            api.MapPut("/homeassistant/access", (HaRequest body) => Told(() =>
            {
                var now = store.Current.HomeAssistant;
                store.SetHomeAssistant(new HaAccess(body.Enabled ?? now.Enabled,
                    string.IsNullOrWhiteSpace(body.BaseUrl) ? now.BaseUrl : body.BaseUrl.Trim(), body.Token?.Trim() ?? now.Token));
                log.LogInformation("Home Assistant access saved for all walls");
                return new { success = true, message = "Home Assistant access saved for all walls." };
            }));

            api.MapPost("/ai/configure", (AiRequest body) => Told(() =>
            {
                store.SetAi(now => now with
                {
                    Provider = body.Provider ?? now.Provider,
                    AzureEndpoint = body.AzureEndpoint ?? now.AzureEndpoint,
                    AzureApiKey = body.AzureApiKey ?? now.AzureApiKey,
                    AzureDeployment = body.AzureDeployment ?? now.AzureDeployment,
                    AzureChatDeployment = body.AzureChatDeployment ?? now.AzureChatDeployment,
                    AzureApiVersion = body.AzureApiVersion ?? now.AzureApiVersion,
                    OpenAiApiKey = body.OpenAiApiKey ?? now.OpenAiApiKey,
                    OpenAiModel = body.OpenAiModel ?? now.OpenAiModel
                });
                var ai = store.Current.Ai;
                log.LogInformation("AI access saved for all walls ({Provider})", ai.Provider);
                return new { success = true, configured = ai.CanMakePictures, provider = ai.Provider, message = "AI settings saved" };
            }));
        }

        void MapShares(RouteGroupBuilder shares)
        {
            shares.MapPost("", (ShareRequest body) => Told(() =>
            {
                if (string.IsNullOrWhiteSpace(body.Name) || string.IsNullOrWhiteSpace(body.Server))
                    throw new ArgumentException("Name and server are required");
                var share = store.AddShare(body.Name, body.Server, body.SharePath ?? "", body.Domain, body.Username, body.Password);
                log.LogInformation("Added share {Name}", share.Name);
                return new { success = true, message = $"Share added: {share.Name}", share = View(share) };
            }));

            // Null keeps a value, an empty text removes it.
            shares.MapPut("/{id}", (string id, ShareRequest body) => Told(() => store.UpdateShare(id, s => s with
                {
                    Name = body.Name ?? s.Name,
                    Server = body.Server ?? s.Server,
                    SharePath = body.SharePath ?? s.SharePath,
                    Domain = Changed(body.Domain, s.Domain),
                    Username = Changed(body.Username, s.Username),
                    Password = Changed(body.Password, s.Password),
                    IsDefault = body.IsDefault == true || s.IsDefault
                }) is { } share
                ? new { success = true, message = "Share updated", share = View(share) }
                : new { success = false, message = "Share not found" }));

            shares.MapDelete("/{id}", (string id) => Told(() => store.RemoveShare(id)
                ? new { success = true, message = "Share removed" }
                : new { success = false, message = "Share not found" }));
        }

        void MapStations(RouteGroupBuilder radio)
        {
            radio.MapPost("/stations", (StationRequest body) => Told(() => new
            {
                success = true,
                station = store.AddStation(new SavedStation
                {
                    Name = body.Name ?? "", Url = body.Url ?? "", Favicon = body.Favicon ?? "", Homepage = body.Homepage ?? "",
                    Tags = body.Tags ?? "", Country = body.Country ?? "", CountryCode = body.CountryCode ?? "",
                    Language = body.Language ?? "", Codec = body.Codec ?? "", Bitrate = body.Bitrate, StationUuid = body.StationUuid ?? ""
                })
            }));

            radio.MapPut("/stations/{id}", (string id, StationRequest body) => Told(() =>
            {
                var success = store.UpdateStation(id, body.Name, body.Url, body.Favicon, body.Tags);
                return new { success, message = success ? null : "Station not found" };
            }));

            radio.MapDelete("/stations/{id}", (string id) => Told(() => new { success = store.RemoveStation(id) }));

            radio.MapPost("/stations/{id}/move", (string id, int delta) => Told(() => new { success = store.MoveStation(id, delta) }));

            radio.MapPost("/stations/order", (OrderRequest body) => Told(() =>
            {
                store.OrderStations(body.Ids ?? []);
                return new { success = true };
            }));

            radio.MapPost("/import", async (HttpRequest request, bool? replace) =>
            {
                try
                {
                    var list = await JsonSerializer.DeserializeAsync<List<SavedStation>>(request.Body, JsonSerializerOptions.Web);
                    return await Told(() => new { success = true, added = store.ImportStations(list ?? [], replace ?? false) });
                }
                catch (JsonException e)
                {
                    return Results.Json(new { success = false, message = "Not a station list: " + e.Message });
                }
            });
        }

        // Changes something, tells the walls and answers then, so whoever asks a wall next gets the new state.
        async Task<IResult> Told(Func<object> change)
        {
            try
            {
                var answer = change();
                await processes.ShareAsync();
                return Results.Json(answer);
            }
            catch (ArgumentException e)
            {
                return Results.Json(new { success = false, message = e.Message });
            }
        }
    }

    private static string? Changed(string? wanted, string? now) => wanted == null ? now : wanted == "" ? null : wanted;

    // The password never goes to a browser.
    private static object View(NetworkShare s) => new
    {
        s.Id, s.Name, s.Server, s.SharePath, s.Domain, s.Username, hasPassword = !string.IsNullOrEmpty(s.Password), s.IsDefault
    };
}
