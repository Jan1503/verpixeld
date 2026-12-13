using System.Text.Json;

namespace verpixeld.WebApi;

/// <summary>Parameters of an extension as they arrive in JSON.</summary>
internal static class ExtensionConfig
{
    /// <summary>Plain values for the parameter binder; lists and objects stay JSON text. Names may start small.</summary>
    public static Dictionary<string, object>? Read(JsonElement? config)
    {
        if (config is not { ValueKind: JsonValueKind.Object } json) return null;
        var values = new Dictionary<string, object>();
        foreach (var property in json.EnumerateObject())
        {
            if (property.Name.Length == 0) continue;
            values[char.ToUpperInvariant(property.Name[0]) + property.Name[1..]] = property.Value.ValueKind switch
            {
                JsonValueKind.Number => property.Value.TryGetInt32(out var i) ? i
                    : property.Value.TryGetInt64(out var l) ? l
                    : property.Value.GetDouble(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => property.Value.GetString() ?? string.Empty,
                _ => property.Value.ToString()
            };
        }
        return values;
    }
}
