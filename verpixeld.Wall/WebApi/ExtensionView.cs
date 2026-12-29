using System.Text.Json;
using System.Text.Json.Serialization;
using CanvasManagement.Interfaces;
using verpixeld.Layout;

namespace verpixeld.WebApi;

/// <summary>An extension as the API describes it: what can be set, which presets it has and what it can do.</summary>
public sealed record ExtensionView(
    string Name, string DisplayName, string Category, string Description, string IconData, string SetupPage,
    IReadOnlyList<ExtensionView.Parameter> Parameters, IReadOnlyList<ExtensionView.Preset> Presets,
    IReadOnlyList<ExtensionView.Action> Actions)
{
    /// <param name="Kind">Scalar, Enum, Color, Object or List; the last two have <paramref name="Fields" />.</param>
    /// <param name="Group">Where the settings show it; parameters come in the order to show them.</param>
    public sealed record Parameter(
        string Name, string DisplayName, string Description, string ParameterType, string Kind, string Group, bool IsReadOnly,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? DefaultValue,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? MinValue,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? MaxValue,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Unit,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? EnumValues,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Parameter>? Fields);

    /// <param name="Values">What it sets, by the name of the parameter.</param>
    public sealed record Preset(string Id, string Name, string Description, IReadOnlyDictionary<string, JsonElement> Values);

    /// <param name="Hidden">For programs, such as the extension's own setup page; no button for people.</param>
    public sealed record Action(
        string Name, string DisplayName, string Category, string Description, string? KeyboardShortcut, bool Hidden,
        IReadOnlyList<Argument> Arguments);

    public sealed record Argument(
        string Name, string ParameterType, bool IsOptional,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? DefaultValue);

    public static ExtensionView Of(ExtensionTypeInfo type) => new(
        type.Name, type.DisplayName, type.Category, type.Description, type.IconData ?? "", type.SetupPage ?? "",
        type.Parameters.Select(Of).ToList(),
        type.Presets.Select(p => new Preset(p.Id, p.Name, p.Description,
            p.Values.ToDictionary(v => v.Key, v => ExtensionJson.ToJson(v.Value)))).ToList(),
        type.Methods.Select(m => new Action(m.Name, m.DisplayName, m.Category, m.Description, m.KeyboardShortcut, m.Hidden,
            m.Parameters.Select(p => new Argument(p.Name, p.TypeName, p.IsOptional, Json(p.DefaultValue))).ToList())).ToList());

    private static Parameter Of(ExtensionParameterInfo p) => new(
        p.Name, string.IsNullOrWhiteSpace(p.DisplayName) ? p.Name : p.DisplayName, p.Description, p.ParameterType.Name,
        p.Kind.ToString(), p.Group.ToString(), p.IsReadOnly, Json(p.DefaultValue), p.MinValue, p.MaxValue, p.Unit, p.EnumValues,
        p.Fields is { Count: > 0 } fields ? fields.Select(Of).ToList() : null);

    private static JsonElement? Json(object? value) => value == null ? null : ExtensionJson.ToJson(value);
}
