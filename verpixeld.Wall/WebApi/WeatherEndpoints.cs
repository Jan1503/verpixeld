using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;

namespace verpixeld.WebApi;

/// <summary>
///     Weather for the panels' screensaver from open-meteo.com (no key): GET /api/weather?lat=&amp;lon=&amp;place=.
///     Now and three days; one answer per place is kept for 15 minutes, so many panels cost one request.
///     It used to be fetched by the reTerminal's panel service; panels without an HTTPS stack of their own
///     (the ESP32-P4) get it here.
/// </summary>
public static class WeatherEndpoints
{
    private static ILogger Log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly ConcurrentDictionary<string, (DateTime At, JsonObject Data)> Cache = new();

    public static void MapWeatherEndpoints(this WebApplication app)
    {
        Log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WeatherEndpoints));
        app.MapGet("/api/weather", async (double? lat, double? lon, string? place) =>
        {
            if (lat is not { } la || lon is not { } lo || Math.Abs(la) > 90 || Math.Abs(lo) > 180)
                return Results.Json(new ApiResponse<object>(false, Error: "lat and lon are required"));
            var key = string.Create(CultureInfo.InvariantCulture, $"{la:0.##},{lo:0.##}");
            if (Cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(15))
                return Results.Json(new ApiResponse<object>(true, WithPlace(hit.Data, place)));
            try
            {
                var data = await FetchAsync(la, lo);
                if (data == null) return Results.Json(new ApiResponse<object>(false, Error: "no weather data"));
                Cache[key] = (DateTime.UtcNow, data);
                return Results.Json(new ApiResponse<object>(true, WithPlace(data, place)));
            }
            catch (Exception ex)
            {
                Log.LogWarning("open-meteo: {Message}", ex.Message);
                // An older answer is better than none.
                if (hit.Data != null) return Results.Json(new ApiResponse<object>(true, WithPlace(hit.Data, place)));
                return Results.Json(new ApiResponse<object>(false, Error: "weather service does not answer"));
            }
        });
    }

    private static JsonObject WithPlace(JsonObject data, string? place)
    {
        var copy = (JsonObject)data.DeepClone();
        copy["place"] = place ?? "";
        return copy;
    }

    private static async Task<JsonObject?> FetchAsync(double lat, double lon)
    {
        var url = string.Create(CultureInfo.InvariantCulture,
                      $"https://api.open-meteo.com/v1/forecast?latitude={lat:0.####}&longitude={lon:0.####}") +
                  "&current=temperature_2m,weather_code,is_day,wind_speed_10m" +
                  "&daily=temperature_2m_max,temperature_2m_min,weather_code,precipitation_probability_max" +
                  "&timezone=auto&forecast_days=3";
        var json = JsonNode.Parse(await Http.GetStringAsync(url));
        var cur = json?["current"];
        var daily = json?["daily"];
        if (cur == null || daily == null) return null;
        var days = new JsonArray();
        for (var i = 0; i < 3; i++)
            days.Add(new JsonObject
            {
                ["date"] = (string?)daily["time"]?[i],
                ["max"] = (double?)daily["temperature_2m_max"]?[i],
                ["min"] = (double?)daily["temperature_2m_min"]?[i],
                ["code"] = (int?)daily["weather_code"]?[i],
                ["rain"] = (int?)daily["precipitation_probability_max"]?[i]
            });
        return new JsonObject
        {
            ["temp"] = (double?)cur["temperature_2m"],
            ["code"] = (int?)cur["weather_code"],
            ["day"] = (int?)cur["is_day"] == 1,
            ["wind"] = (double?)cur["wind_speed_10m"],
            ["days"] = days
        };
    }
}
