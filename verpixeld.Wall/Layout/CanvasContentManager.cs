using System.Text.Json;
using CanvasManagement;
using CanvasManagement.Interfaces;
using verpixeld.Interfaces;
using verpixeld.MediaPlayer.Audio;

namespace verpixeld.Layout;

/// <summary>
///     Runs the extensions on the canvases
/// </summary>
[LogTag("CONTENT")]
public class CanvasContentManager(
    IDisplayLayoutManager layoutManager,
    CanvasManager canvasManager,
    ILogger<CanvasContentManager> log,
    IExtensionDiscovery extensions,
    ExtensionAudioMixer audioMixer)
    : ICanvasContentManager
{
    private readonly ILogger<CanvasContentManager> _log = log;
    private readonly Dictionary<string, CanvasContent> _canvasContents = new();

    // Serializes all content mutations (assign/stop/resize/update/rename) so concurrent HTTP requests
    // (e.g. rapid drag-resize) can't recreate/dispose the same canvas from two threads at once — that race
    // crashed the native renderer (segfault). Monitor is reentrant, so nested calls are fine.
    private readonly object _opLock = new();

    /// <inheritdoc />
    public event Action<CanvasContent>? SettingsChanged;

    /// <summary>Extensions running now (display name, instance), for the audio panel's title.</summary>
    public IReadOnlyList<(string Name, ICanvasExtension Extension)> RunningExtensions()
    {
        lock (_opLock)
            return _canvasContents.Values.Select(c => (c.ExtensionDisplayName, c.Extension)).ToList();
    }

    /// <inheritdoc />
    public ExtensionTypeInfo FindExtension(string displayName) =>
        extensions.GetByDisplayName(displayName) ?? throw new InvalidOperationException($"There is no extension '{displayName}'");

    /// <inheritdoc />
    public CanvasContent AssignExtension(string canvasName, string extensionDisplayName,
        IReadOnlyDictionary<string, JsonElement>? settings = null, bool rotating = false)
    {
        lock (_opLock)
        {
            var canvas = layoutManager.GetCanvas(canvasName)
                         ?? throw new InvalidOperationException($"Canvas '{canvasName}' not found in current layout");
            var type = FindExtension(extensionDisplayName);

            StopContent(canvasName, LogLevel.Debug);
            canvasManager.UseExtensionAudio(audioMixer);

            try
            {
                var extension = extensions.Create(canvas, type.Name)
                                ?? throw new InvalidOperationException($"Extension '{extensionDisplayName}' could not be created");
                var content = new CanvasContent
                {
                    CanvasName = canvasName,
                    Type = type,
                    Extension = extension,
                    Settings = new ExtensionSettings(extension, type),
                    StartedAt = DateTime.UtcNow
                };
                if (settings != null) content.Settings.Restore(settings, _log);

                extension.Start();
                _canvasContents[canvasName] = content;
                if (extension is ICanvasAudioSource source) audioMixer.Attach(source);

                _log.Log(rotating ? LogLevel.Debug : LogLevel.Information, "Extension '{ExtensionDisplayName}' started on '{CanvasName}'", type.DisplayName, canvasName);
                return content;
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Error assigning extension '{ExtensionDisplayName}'", extensionDisplayName);
                throw;
            }
        }
    }

    /// <inheritdoc />
    public CanvasContent ChangeSettings(string canvasName, IReadOnlyDictionary<string, JsonElement> settings) =>
        Change(canvasName, s => s.Apply(settings));

    /// <inheritdoc />
    public CanvasContent RestartContent(string canvasName)
    {
        lock (_opLock)
        {
            var content = Running(canvasName);
            return AssignExtension(canvasName, content.ExtensionDisplayName, content.Settings.Chosen);
        }
    }

    /// <inheritdoc />
    public CanvasContent ResetSettings(string canvasName)
    {
        CanvasContent content;
        lock (_opLock) content = AssignExtension(canvasName, Running(canvasName).ExtensionDisplayName);
        SettingsChanged?.Invoke(content);
        return content;
    }

    /// <inheritdoc />
    public CanvasContent ApplyPreset(string canvasName, string presetId) =>
        Change(canvasName, s => s.ApplyPreset(presetId));

    /// <inheritdoc />
    public object? InvokeAction(string canvasName, string action, IReadOnlyList<JsonElement> arguments)
    {
        // Not under the lock: an action may take long, and the wall must go on meanwhile.
        var content = Running(canvasName);
        var revision = content.Settings.Revision;
        var result = content.Settings.Invoke(action, arguments);
        if (content.Settings.Revision != revision) SettingsChanged?.Invoke(content);
        return result;
    }

    private CanvasContent Change(string canvasName, Action<ExtensionSettings> change)
    {
        CanvasContent content;
        lock (_opLock)
        {
            content = Running(canvasName);
            change(content.Settings);
        }
        SettingsChanged?.Invoke(content);
        return content;
    }

    private CanvasContent Running(string canvasName) =>
        GetContent(canvasName) ?? throw new InvalidOperationException($"No extension runs on canvas '{canvasName}'");

    /// <summary>
    ///     Resizes/repositions a canvas and, if it currently hosts an extension, rebuilds that extension on the
    ///     new canvas so it re-reads the new dimensions (most extensions cache their scale in Start()). It gets
    ///     the settings somebody chose, not all current values, so its auto-fit (e.g. BinaryClock LED size)
    ///     runs again for the new dimensions.
    /// </summary>
    public bool ResizeCanvas(string canvasName, int x, int y, int width, int height)
    {
        lock (_opLock)
        {
            var content = GetContent(canvasName);

            // Tear down the current content before the backbuffer is reallocated.
            StopContent(canvasName);

            if (layoutManager.ResizeCanvas(canvasName, x, y, width, height) == null)
            {
                _log.LogWarning("ResizeCanvas: canvas '{CanvasName}' not found", canvasName);
                return false;
            }

            if (content != null) AssignExtension(canvasName, content.ExtensionDisplayName, content.Settings.Chosen);
            return true;
        }
    }

    /// <inheritdoc />
    public void RenameCanvasContent(string oldName, string newName)
    {
        lock (_opLock)
            if (oldName != newName && _canvasContents.Remove(oldName, out var content))
                _canvasContents[newName] = content with { CanvasName = newName };
    }

    /// <inheritdoc />
    public void StopContent(string canvasName) => StopContent(canvasName, LogLevel.Information);

    private void StopContent(string canvasName, LogLevel level)
    {
        lock (_opLock)
        {
            if (!_canvasContents.Remove(canvasName, out var content)) return;
            if (content.Extension is ICanvasAudioSource source) audioMixer.Detach(source);
            Try("stopping", content.Extension.Stop);
            if (content.Extension is IDisposable disposable) Try("disposing", disposable.Dispose);
            Try("clearing", () => layoutManager.GetCanvas(canvasName)?.Clear());
            _log.Log(level, "✓ Content stopped on '{CanvasName}'", canvasName);
        }

        // An extension that fails to end must not keep the canvas.
        void Try(string what, Action act)
        {
            try { act(); }
            catch (Exception ex) { _log.LogError("Error {What} '{CanvasName}': {Message}", what, canvasName, ex.Message); }
        }
    }

    /// <inheritdoc />
    public void StopAllContent()
    {
        foreach (var canvasName in _canvasContents.Keys.ToList()) StopContent(canvasName);
    }

    /// <inheritdoc />
    public CanvasContent? GetContent(string canvasName) => _canvasContents.GetValueOrDefault(canvasName);

    /// <inheritdoc />
    public IEnumerable<CanvasContent> GetAllContents() => _canvasContents.Values;
}

/// <summary>
///     An extension that runs on a canvas
/// </summary>
public sealed record CanvasContent
{
    public required string CanvasName { get; init; }
    public required ExtensionTypeInfo Type { get; init; }
    public required ICanvasExtension Extension { get; init; }
    public required ExtensionSettings Settings { get; init; }
    public DateTime StartedAt { get; init; }

    public string ExtensionDisplayName => Type.DisplayName;
}
