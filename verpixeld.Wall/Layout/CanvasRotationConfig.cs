using System.Text.Json;
using System.Text.Json.Serialization;

namespace verpixeld.Layout;

/// <summary>Transition used when a canvas swaps to its next rotation step.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CanvasTransition
{
    Instant,
    Fade
}

/// <summary>
///     One step in a canvas content rotation. <see cref="Type" /> is "extension" (default) or "media".
///     For an extension step, <see cref="Extension" /> + <see cref="Config" /> are the params snapshot.
///     For a media step, <see cref="Config" /> carries { file, loop }.
/// </summary>
public class RotationStep
{
    public string Type { get; set; } = "extension";
    public string Extension { get; set; } = string.Empty;
    public Dictionary<string, JsonElement>? Config { get; set; }

    /// <summary>A setting as text; null when there is none.</summary>
    public string? Text(string name) =>
        Config?.TryGetValue(name, out var value) == true && value.ToString() is { Length: > 0 } text ? text : null;
}

/// <summary>
///     Per-canvas content rotation: cycles a single canvas through a list of contents on a timer,
///     optionally with a fade transition. Independent of the scene (whole-layout) playlist.
/// </summary>
public class CanvasRotationConfig
{
    public bool Enabled { get; set; }
    public int IntervalSeconds { get; set; } = 12;
    public bool Loop { get; set; } = true;
    public CanvasTransition Transition { get; set; } = CanvasTransition.Fade;

    /// <summary>
    ///     Switch on multiples of the interval on the clock of the machine, so every synced canvas with the same
    ///     interval switches at the same moment. Otherwise the interval counts from the start of this rotation.
    /// </summary>
    public bool Sync { get; set; }

    public List<RotationStep> Steps { get; set; } = new();
}
