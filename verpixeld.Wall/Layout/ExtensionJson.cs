using System.Text.Json;
using System.Text.Json.Serialization;
using SkiaSharp;

namespace verpixeld.Layout;

/// <summary>
///     How values of extension parameters look in JSON, in the API as well as in saved layouts: colours as
///     "#AARRGGBB", enums by name, lists and groups as plain JSON.
/// </summary>
public static class ExtensionJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter(), new SKColorJsonConverter() }
    };

    public static JsonElement ToJson(object? value) => JsonSerializer.SerializeToElement(value, Options);

    public static object? FromJson(JsonElement value, Type type) => value.Deserialize(type, Options);
}

/// <summary>Writes "#AARRGGBB"; reads hex with or without '#' and packed 0xAARRGGBB numbers.</summary>
public sealed class SKColorJsonConverter : JsonConverter<SKColor>
{
    public override SKColor Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetUInt32(out var packed)) return new SKColor(packed);
        if (reader.TokenType == JsonTokenType.String && SKColor.TryParse(reader.GetString(), out var color)) return color;
        throw new JsonException("Not a color.");
    }

    public override void Write(Utf8JsonWriter writer, SKColor value, JsonSerializerOptions options) =>
        writer.WriteStringValue($"#{value.Alpha:X2}{value.Red:X2}{value.Green:X2}{value.Blue:X2}");
}
