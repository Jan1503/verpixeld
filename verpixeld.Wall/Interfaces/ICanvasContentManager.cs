using System.Text.Json;
using CanvasManagement.Interfaces;
using verpixeld.Layout;

namespace verpixeld.Interfaces;

/// <summary>
///     Runs the extensions on the canvases.
/// </summary>
public interface ICanvasContentManager
{
    /// <summary>Settings of the extension on a canvas were changed, by hand, by a preset or by an action.</summary>
    event Action<CanvasContent>? SettingsChanged;

    /// <summary>
    ///     Starts an extension on a canvas in place of what runs there.
    /// </summary>
    /// <param name="settings">Saved settings; what the extension does not know (any more) is left out.</param>
    CanvasContent AssignExtension(string canvasName, string extensionDisplayName,
        IReadOnlyDictionary<string, JsonElement>? settings = null, bool rotating = false);

    /// <summary>An extension by its display name.</summary>
    /// <exception cref="InvalidOperationException">There is none.</exception>
    ExtensionTypeInfo FindExtension(string displayName);

    /// <summary>
    ///     Resizes/repositions a canvas, rebuilding any hosted extension at the new dimensions while
    ///     preserving its parameter values. Returns false if the canvas does not exist.
    /// </summary>
    bool ResizeCanvas(string canvasName, int x, int y, int width, int height);

    /// <summary>
    ///     Re-keys tracked content from an old canvas name to a new one (used when a canvas is renamed).
    /// </summary>
    void RenameCanvasContent(string oldName, string newName);

    /// <summary>
    ///     Stops content on a specific canvas
    /// </summary>
    void StopContent(string canvasName);

    /// <summary>
    ///     Stops all active content
    /// </summary>
    void StopAllContent();

    /// <summary>
    ///     What runs on a canvas, or null
    /// </summary>
    CanvasContent? GetContent(string canvasName);

    /// <summary>
    ///     Gets all active content
    /// </summary>
    IEnumerable<CanvasContent> GetAllContents();

    /// <summary>Sets the named settings, or none of them (<see cref="ExtensionSettingsException" />).</summary>
    CanvasContent ChangeSettings(string canvasName, IReadOnlyDictionary<string, JsonElement> settings);

    /// <summary>Starts the extension on a canvas afresh, with the settings somebody chose.</summary>
    CanvasContent RestartContent(string canvasName);

    /// <summary>Starts the extension on a canvas afresh, with every setting at its default.</summary>
    CanvasContent ResetSettings(string canvasName);

    /// <summary>Gives the extension on a canvas the look of one of its presets.</summary>
    CanvasContent ApplyPreset(string canvasName, string presetId);

    /// <summary>Does something the extension on a canvas offers.</summary>
    object? InvokeAction(string canvasName, string action, IReadOnlyList<JsonElement> arguments);
}
