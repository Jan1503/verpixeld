using System.Text.Json.Serialization;

namespace verpixeld.Contracts;

/// <summary>
///     Settings that exist once for all walls. The orchestrator keeps them, a wall reads them and never saves
///     them. Never changed in place: a change makes a new object, so "is it the same one?" answers "did it change?".
/// </summary>
public sealed record SharedSettings(
    HaAccess HomeAssistant, AiAccess Ai, IReadOnlyList<NetworkShare> Shares, IReadOnlyList<SavedStation> Stations)
{
    public static SharedSettings Empty { get; } = new(new HaAccess(false, "http://homeassistant.local:8123", ""), new AiAccess(), [], []);
}

/// <summary>Where Home Assistant is and the long-lived token for it.</summary>
public sealed record HaAccess(bool Enabled, string BaseUrl, string Token);

/// <summary>Keys and models of the AI services.</summary>
public sealed record AiAccess
{
    /// <summary>Who makes the pictures: azure or openai. Chat is always Azure.</summary>
    public string Provider { get; init; } = "azure";

    public string? AzureEndpoint { get; init; }
    public string? AzureApiKey { get; init; }
    public string AzureApiVersion { get; init; } = "2025-04-01-preview";

    /// <summary>Deployment of the image model, e.g. gpt-image-1.</summary>
    public string? AzureDeployment { get; init; }

    public string? AzureChatDeployment { get; init; }
    public string? OpenAiApiKey { get; init; }
    public string OpenAiModel { get; init; } = "dall-e-3";

    [JsonIgnore]
    public bool CanMakePictures => Provider == "azure"
        ? AzureEndpoint is { Length: > 0 } && AzureApiKey is { Length: > 0 } && AzureDeployment is { Length: > 0 }
        : OpenAiApiKey is { Length: > 0 };

    [JsonIgnore]
    public bool CanChat => AzureEndpoint is { Length: > 0 } && AzureApiKey is { Length: > 0 } && AzureChatDeployment is { Length: > 0 };
}

/// <summary>An SMB share. The password is readable here; in the orchestrator's file it is encrypted.</summary>
public sealed record NetworkShare(
    string Id, string Name, string Server, string SharePath, string? Domain, string? Username, string? Password,
    bool IsDefault, DateTime CreatedAt);

/// <summary>A saved radio station. How often a wall played it is the wall's own business.</summary>
public sealed record SavedStation
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Url { get; init; } = "";
    public string Favicon { get; init; } = "";
    public string Homepage { get; init; } = "";
    public string Tags { get; init; } = "";
    public string Country { get; init; } = "";
    public string CountryCode { get; init; } = "";
    public string Language { get; init; } = "";
    public string Codec { get; init; } = "";
    public int Bitrate { get; init; }

    /// <summary>Radio Browser station id, when the station came from a search.</summary>
    public string StationUuid { get; init; } = "";

    public DateTime AddedAt { get; init; }

    /// <summary>The same stream or the same entry of the Radio Browser.</summary>
    public bool IsSameAs(string? uuid, string url) =>
        (StationUuid is { Length: > 0 } && StationUuid == uuid) || string.Equals(Url.Trim(), url.Trim(), StringComparison.OrdinalIgnoreCase);

    public static bool IsStream(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
}
