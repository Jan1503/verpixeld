using System.Text.Json;
using CanvasManagement.Interfaces;
using verpixeld.Configuration;
using verpixeld.Interfaces;
using verpixeld.Layout;
using verpixeld.Services;

namespace verpixeld.WebApi;

/// <summary>
///     The extensions there are, and the one on a canvas: what it is, its settings, presets and actions.
/// </summary>
public static class ExtensionEndpoints
{
    /// <param name="Settings">Values by the name of the parameter; the rest keeps its default.</param>
    public sealed record AssignRequest(string? Extension, Dictionary<string, JsonElement>? Settings);

    /// <param name="Arguments">In the order the action names them.</param>
    public sealed record ActionRequest(JsonElement[]? Arguments);

    public static void MapExtensionEndpoints(this WebApplication app)
    {
        var extensions = app.Services.GetRequiredService<IExtensionDiscovery>();
        var contents = app.Services.GetRequiredService<ICanvasContentManager>();

        // An extension's own web files (its setup page and what that loads): embedded resources in a Web/
        // folder of the extension's assembly. Generic: the host only knows that extensions may bring pages.
        app.MapGet("/extensions/{name}/{file}", (string name, string file) =>
        {
            if (!ExtensionWebFile.IsSafeName(file) || extensions.GetByTypeName(name) is not { } type) return Results.NotFound();
            var bytes = ExtensionWebFile.Read(type.Type.Assembly, file);
            return bytes == null ? Results.NotFound() : Results.File(bytes, ExtensionWebFile.ContentType(file));
        });

        // Alphabetical by the name users see, so every picker lists them in the same order.
        app.MapGet("/api/extensions/available", () => ApiResponse.Ok(extensions.GetAvailableInfo()
            .OrderBy(t => t.DisplayName, StringComparer.InvariantCultureIgnoreCase).Select(ExtensionView.Of).ToList()));

        app.MapGet("/api/canvas/{name}/extension", (string name) => Answer(() => contents.GetContent(name) is { } content
            ? ApiResponse.Ok(View(content))
            : ApiResponse.Fail($"No extension runs on canvas '{name}'")));

        app.MapPut("/api/canvas/{name}/extension", (string name, AssignRequest body) => Answer(() =>
        {
            if (string.IsNullOrWhiteSpace(body.Extension)) return ApiResponse.Fail("extension is needed");
            if (SystemOverlayCanvases.IsSystem(name)) return ApiResponse.Fail($"'{name}' is a host overlay and cannot take content");
            if (body.Settings != null) ExtensionSettings.Check(contents.FindExtension(body.Extension), body.Settings);
            return ApiResponse.Ok(View(contents.AssignExtension(name, body.Extension, body.Settings)));
        }));

        app.MapDelete("/api/canvas/{name}/extension", (string name) => Answer(() =>
        {
            contents.StopContent(name);
            return ApiResponse.Ok($"Nothing runs on '{name}' any more");
        }));

        app.MapPost("/api/canvas/{name}/extension/restart", (string name) =>
            Answer(() => ApiResponse.Ok(View(contents.RestartContent(name)))));

        app.MapPatch("/api/canvas/{name}/extension/settings", (string name, Dictionary<string, JsonElement> body) =>
            Answer(() => ApiResponse.Ok(Settings(contents.ChangeSettings(name, body)))));

        app.MapDelete("/api/canvas/{name}/extension/settings", (string name) =>
            Answer(() => ApiResponse.Ok(Settings(contents.ResetSettings(name)))));

        app.MapPost("/api/canvas/{name}/extension/presets/{id}", (string name, string id) =>
            Answer(() => ApiResponse.Ok(Settings(contents.ApplyPreset(name, id)))));

        app.MapPost("/api/canvas/{name}/extension/actions/{action}", (string name, string action, ActionRequest? body) => Answer(() =>
        {
            var result = contents.InvokeAction(name, action, body?.Arguments ?? []);
            var content = contents.GetContent(name);
            return ApiResponse.Ok(new
            {
                result = ExtensionJson.ToJson(result),
                revision = content?.Settings.Revision,
                settings = content?.Settings.Read()
            });
        }));
    }

    /// <summary>Everything about the extension on a canvas in one answer.</summary>
    private static object View(CanvasContent content) => new
    {
        canvas = content.CanvasName,
        startedAt = content.StartedAt,
        extension = ExtensionView.Of(content.Type),
        revision = content.Settings.Revision,
        settings = content.Settings.Read()
    };

    private static object Settings(CanvasContent content) => new
    {
        revision = content.Settings.Revision,
        settings = content.Settings.Read()
    };

    /// <summary>What is wrong, in words; for settings also by name in <c>detail</c>.</summary>
    internal static IResult Answer(Func<IResult> answer)
    {
        try { return answer(); }
        catch (ExtensionSettingsException ex) { return ApiResponse.Fail(ex.Message, ex.Errors); }
        catch (Exception ex) { return ApiResponse.Error(ex); }
    }
}
