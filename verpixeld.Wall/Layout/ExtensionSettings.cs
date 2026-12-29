using System.Globalization;
using System.Reflection;
using System.Text.Json;
using CanvasManagement.Interfaces;
using SkiaSharp;

namespace verpixeld.Layout;

/// <summary>Settings an extension does not take, with the reason for each.</summary>
public sealed class ExtensionSettingsException(IReadOnlyDictionary<string, string> errors)
    : Exception(string.Join(" ", errors.Select(e => $"{e.Key}: {e.Value}")))
{
    public IReadOnlyDictionary<string, string> Errors { get; } = errors;
}

/// <summary>
///     The settings of one running extension, and the only way to them: reads, checks and sets the parameters, and
///     remembers the values somebody chose, by hand, by a preset or by an action. With these the extension
///     is built again after a resize or in a rotation; what it worked out by itself (a size that fits the
///     canvas) is not among them, so it can do so again.
/// </summary>
public sealed class ExtensionSettings(ICanvasExtension extension, ExtensionTypeInfo type)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, JsonElement> _chosen = [];
    private int _revision;

    /// <summary>Goes up with every change.</summary>
    public int Revision => Volatile.Read(ref _revision);

    /// <summary>The values somebody chose.</summary>
    public Dictionary<string, JsonElement> Chosen
    {
        get { lock (_lock) return new Dictionary<string, JsonElement>(_chosen); }
    }

    /// <summary>All values as they are now.</summary>
    public Dictionary<string, JsonElement> Read() =>
        type.Parameters.ToDictionary(p => p.Name, p => ExtensionJson.ToJson(p.Property.GetValue(extension)));

    /// <summary>Checks settings from outside without an extension that runs.</summary>
    /// <exception cref="ExtensionSettingsException">At least one is not possible.</exception>
    public static void Check(ExtensionTypeInfo type, IReadOnlyDictionary<string, JsonElement> settings) => Convert(type, settings);

    /// <summary>Sets the named parameters, or none of them.</summary>
    /// <exception cref="ExtensionSettingsException">At least one is not possible; nothing was changed.</exception>
    public void Apply(IReadOnlyDictionary<string, JsonElement> settings)
    {
        var values = Convert(type, settings);
        lock (_lock)
        {
            var before = Read();
            var set = new Stack<(ExtensionParameterInfo Parameter, object? Old)>();
            foreach (var (parameter, value) in values)
                try
                {
                    set.Push((parameter, parameter.Property.GetValue(extension)));
                    Set(parameter, value);
                }
                catch (Exception ex)
                {
                    foreach (var (done, old) in set) Set(done, old);
                    throw new ExtensionSettingsException(new Dictionary<string, string> { [parameter.Name] = ex.Message });
                }
            Remember(before, values.Select(v => v.Parameter.Name));
        }
    }

    /// <summary>Gives the extension the look of a preset.</summary>
    public void ApplyPreset(string id)
    {
        var preset = type.Presets.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"'{type.DisplayName}' has no preset '{id}'.");
        Apply(preset.Values.ToDictionary(v => v.Key, v => ExtensionJson.ToJson(v.Value)));
    }

    /// <summary>
    ///     Does something the extension offers and remembers what that changed. An action may take its time (a
    ///     picture of a camera), so settings can be changed meanwhile.
    /// </summary>
    public object? Invoke(string action, IReadOnlyList<JsonElement> arguments)
    {
        var method = type.Methods.FirstOrDefault(m => m.Name.Equals(action, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"'{type.DisplayName}' has no action '{action}'.");
        var values = Arguments(method, arguments);
        var before = Read();
        var result = method.Method.Invoke(extension, BindingFlags.DoNotWrapExceptions, null, values, null);
        lock (_lock) Remember(before, []);
        return result;
    }

    /// <summary>
    ///     Settings from a file. What the extension no longer knows or understands is left out and logged, so an old
    ///     layout still loads.
    /// </summary>
    public void Restore(IReadOnlyDictionary<string, JsonElement> settings, ILogger log)
    {
        lock (_lock)
            foreach (var (name, json) in settings)
            {
                if (Find(type, name) is not { IsReadOnly: false } parameter)
                {
                    log.LogInformation("'{Extension}' has no setting '{Name}' any more", type.DisplayName, name);
                    continue;
                }
                try
                {
                    Set(parameter, ExtensionJson.FromJson(json, parameter.ParameterType));
                    _chosen[parameter.Name] = json;
                }
                catch (Exception ex)
                {
                    log.LogWarning("'{Extension}' does not take {Name} = {Value}: {Message}", type.DisplayName, name, json, ex.Message);
                }
            }
    }

    private void Remember(Dictionary<string, JsonElement> before, IEnumerable<string> set)
    {
        var after = Read();
        var changed = after.Where(v => !JsonElement.DeepEquals(v.Value, before[v.Key])).Select(v => v.Key).ToList();
        foreach (var name in changed.Union(set)) _chosen[name] = after[name];
        if (changed.Count > 0) Interlocked.Increment(ref _revision);
    }

    private void Set(ExtensionParameterInfo parameter, object? value) =>
        parameter.Property.SetValue(extension, value, BindingFlags.DoNotWrapExceptions, null, null, null);

    private static object?[] Arguments(ExtensionMethodInfo method, IReadOnlyList<JsonElement> given)
    {
        if (given.Count > method.Parameters.Count)
            throw new ArgumentException($"'{method.Name}' takes {method.Parameters.Count} arguments, not {given.Count}.");
        return method.Parameters.Select((p, i) =>
        {
            if (i >= given.Count)
                return p.IsOptional ? p.DefaultValue : throw new ArgumentException($"'{method.Name}' needs '{p.Name}'.");
            try { return ExtensionJson.FromJson(given[i], p.ParameterType); }
            catch (JsonException) { throw new ArgumentException($"'{p.Name}' {Expected(p.ParameterType)}."); }
        }).ToArray();
    }

    /// <summary>Names may be in camelCase, as is usual in JSON.</summary>
    private static ExtensionParameterInfo? Find(ExtensionTypeInfo type, string name) =>
        type.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static List<(ExtensionParameterInfo Parameter, object? Value)> Convert(
        ExtensionTypeInfo type, IReadOnlyDictionary<string, JsonElement> settings)
    {
        var values = new List<(ExtensionParameterInfo, object?)>();
        var errors = new Dictionary<string, string>();
        foreach (var (name, json) in settings)
        {
            if (Find(type, name) is not { } parameter) errors[name] = $"'{type.DisplayName}' has no such setting.";
            else if (parameter.IsReadOnly) errors[name] = "Can only be read.";
            else if (Problem(parameter, json) is { } problem) errors[name] = problem;
            else values.Add((parameter, ExtensionJson.FromJson(json, parameter.ParameterType)));
        }
        return errors.Count == 0 ? values : throw new ExtensionSettingsException(errors);
    }

    /// <summary>Why a parameter cannot have this value, or null.</summary>
    private static string? Problem(ExtensionParameterInfo parameter, JsonElement json)
    {
        object? value;
        try { value = ExtensionJson.FromJson(json, parameter.ParameterType); }
        catch (JsonException) { return $"The value {Expected(parameter.ParameterType)}."; }
        if (value is Enum && !Enum.IsDefined(value.GetType(), value)) return $"The value {Expected(parameter.ParameterType)}.";
        if (value is IConvertible number and not (string or bool or Enum or char or DateTime))
        {
            var n = number.ToDouble(CultureInfo.InvariantCulture);
            if (parameter.MinValue is { } min && n < System.Convert.ToDouble(min, CultureInfo.InvariantCulture)) return $"The least is {min}.";
            if (parameter.MaxValue is { } max && n > System.Convert.ToDouble(max, CultureInfo.InvariantCulture)) return $"The most is {max}.";
        }
        return parameter.Kind switch
        {
            ExtensionParameterKind.Object when json.ValueKind == JsonValueKind.Object => ProblemInside(parameter, json, ""),
            ExtensionParameterKind.List when json.ValueKind == JsonValueKind.Array => json.EnumerateArray()
                .Select((item, i) => item.ValueKind == JsonValueKind.Object ? ProblemInside(parameter, item, $"{i + 1}. ") : null)
                .FirstOrDefault(p => p != null),
            _ => null
        };
    }

    private static string? ProblemInside(ExtensionParameterInfo parameter, JsonElement group, string where)
    {
        foreach (var property in group.EnumerateObject())
            if (parameter.Fields?.FirstOrDefault(f => f.Name.Equals(property.Name, StringComparison.OrdinalIgnoreCase)) is { } field
                && Problem(field, property.Value) is { } problem)
                return $"{where}{field.Name}: {problem}";
        return null;
    }

    private static string Expected(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return "must be one of " + string.Join(", ", Enum.GetNames(type));
        if (type == typeof(bool)) return "must be true or false";
        if (type == typeof(SKColor)) return "must be a color like #FF8800 or, with opacity first, #80FF8800";
        if (type == typeof(string)) return "must be a text";
        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal)) return "must be a number";
        return type.IsPrimitive ? "must be a whole number" : "does not have the fields this setting needs";
    }
}
