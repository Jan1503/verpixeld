using System.Text.Json;
using CanvasManagement;
using CanvasManagement.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using verpixeld.Layout;

namespace verpixeld.Tests;

/// <summary>Settings from people, presets, actions and files, on an extension made for the test.</summary>
public class ExtensionSettingsTests
{
    private static readonly ExtensionTypeInfo Type =
        ExtensionDiscoveryService.Default.GetByTypeName(nameof(SampleExtension))!;

    private readonly SampleExtension _sample = new(null!);
    private readonly ExtensionSettings _settings;

    public ExtensionSettingsTests() => _settings = new ExtensionSettings(_sample, Type);

    private static Dictionary<string, JsonElement> Json(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private IReadOnlyDictionary<string, string> Refused(string json) =>
        Assert.Throws<ExtensionSettingsException>(() => _settings.Apply(Json(json))).Errors;

    [Fact]
    public void Sets_only_what_is_named_and_remembers_it()
    {
        _settings.Apply(Json("""{ "speed": 7, "Color": "#80FF0000", "Mode": "Fast" }"""));

        Assert.Equal((7, SampleMode.Fast, true), (_sample.Speed, _sample.Mode, _sample.ShowSeconds));
        Assert.Equal(new SKColor(255, 0, 0, 128), _sample.Color);
        Assert.Equal(["Color", "Mode", "Speed"], _settings.Chosen.Keys.Order());
        Assert.Equal("#80FF0000", _settings.Read()["Color"].GetString());
        Assert.Equal(1, _settings.Revision);
    }

    [Fact]
    public void The_same_value_again_is_no_change()
    {
        _settings.Apply(Json("""{ "ShowSeconds": true }"""));
        Assert.Equal(0, _settings.Revision);
        Assert.True(_settings.Chosen["ShowSeconds"].GetBoolean()); // but it was chosen
    }

    [Fact]
    public void One_wrong_value_and_nothing_changes()
    {
        var errors = Refused("""{ "Speed": 3, "ShowSeconds": "maybe", "Nothing": 1, "State": "on", "Mode": "Slowest", "Color": "reddish" }""");

        Assert.Equal(["Color", "Mode", "Nothing", "ShowSeconds", "State"], errors.Keys.Order());
        Assert.Contains("Calm, Fast", errors["Mode"]);
        Assert.Equal(1, _sample.Speed);
        Assert.Empty(_settings.Chosen);
    }

    [Theory]
    [InlineData("""{ "Speed": 11 }""", "Speed")]
    [InlineData("""{ "Speed": 0 }""", "Speed")]
    [InlineData("""{ "Speed": 1.5 }""", "Speed")]
    [InlineData("""{ "Speed": null }""", "Speed")]
    [InlineData("""{ "Mode": 99 }""", "Mode")]
    [InlineData("""{ "Entries": [{ "Size": 3 }, { "Size": 99 }] }""", "Entries")]
    [InlineData("""{ "Entries": "none" }""", "Entries")]
    public void Refuses_what_does_not_fit(string json, string name) => Assert.Equal([name], Refused(json).Keys);

    [Fact]
    public void A_wrong_field_in_a_list_is_named() =>
        Assert.StartsWith("2. Size:", Refused("""{ "Entries": [{ "Size": 3 }, { "Size": 99 }] }""")["Entries"]);

    [Fact]
    public void A_setter_that_refuses_takes_the_others_back()
    {
        var errors = Refused("""{ "Speed": 5, "Picky": "no" }""");
        Assert.Equal("Not this one", errors["Picky"]);
        Assert.Equal(1, _sample.Speed);
    }

    [Fact]
    public void Lists_replace_the_old_entries()
    {
        _settings.Apply(Json("""{ "Entries": [{ "Text": "a", "Size": 3 }, { "Text": "b" }] }"""));
        Assert.Equal([("a", 3), ("b", 1)], _sample.Entries.Select(e => (e.Text, e.Size)));
    }

    [Fact]
    public void A_preset_changes_its_values_and_no_others()
    {
        _settings.Apply(Json("""{ "ShowSeconds": false }"""));
        _settings.ApplyPreset("LOUD");
        Assert.Equal((10, SampleMode.Fast, false), (_sample.Speed, _sample.Mode, _sample.ShowSeconds));
        _settings.ApplyPreset("quiet");
        Assert.Equal((1, SampleMode.Calm, false), (_sample.Speed, _sample.Mode, _sample.ShowSeconds));
        Assert.Throws<InvalidOperationException>(() => _settings.ApplyPreset("nothing"));
    }

    [Fact]
    public void What_an_action_changes_is_remembered()
    {
        Assert.Equal(4, _settings.Invoke("faster", [JsonSerializer.SerializeToElement(3)]));
        Assert.Equal(4, _settings.Chosen["Speed"].GetInt32());
        Assert.Equal(1, _settings.Revision);

        Assert.Equal(5, _settings.Invoke("Faster", [])); // its default is 1
    }

    [Fact]
    public void Actions_say_what_they_cannot_do()
    {
        Assert.Throws<InvalidOperationException>(() => _settings.Invoke("ToString", []));
        Assert.Throws<ArgumentException>(() => _settings.Invoke("Faster", [JsonSerializer.SerializeToElement("much")]));
        Assert.Throws<ArgumentException>(() => _settings.Invoke("Faster", Enumerable.Repeat(JsonSerializer.SerializeToElement(1), 2).ToList()));
        Assert.Equal("Broken", Assert.Throws<InvalidOperationException>(() => _settings.Invoke("Break", [])).Message);
    }

    [Fact]
    public void A_file_with_old_settings_still_loads()
    {
        _settings.Restore(Json("""{ "Gone": 1, "State": "x", "Mode": "Removed", "Speed": 6, "Color": "FF00FF00" }"""), NullLogger.Instance);
        Assert.Equal((6, SampleMode.Calm), (_sample.Speed, _sample.Mode));
        Assert.Equal(SKColors.Lime, _sample.Color);
        Assert.Equal(["Color", "Speed"], _settings.Chosen.Keys.Order());
    }
}

public enum SampleMode { Calm, Fast }

public sealed class SampleEntry
{
    [ExtensionParameter("Text", "")] public string Text { get; set; } = "";

    [ExtensionParameter("Size", "", MinValue = 1, MaxValue = 9)]
    public int Size { get; set; } = 1;
}

[ExtensionInfo("Settings Sample", "For the tests", "Tests")]
public sealed class SampleExtension(ICanvas canvas) : ICanvasExtension, IExtensionPresets
{
    private string _picky = "yes";

    public static IReadOnlyList<ExtensionPreset> Presets { get; } =
    [
        new("quiet", "Quiet", "", new Dictionary<string, object> { [nameof(Speed)] = 1, [nameof(Mode)] = SampleMode.Calm }),
        new("loud", "Loud", "", new Dictionary<string, object> { [nameof(Speed)] = 10, [nameof(Mode)] = SampleMode.Fast })
    ];

    public string Name => "Settings Sample";
    public bool IsRunning { get; private set; }
    public ICanvas Canvas => canvas;

    public void Start() => IsRunning = true;
    public void Stop() => IsRunning = false;

    [ExtensionParameter("Speed", "", MinValue = 1, MaxValue = 10, Group = ParameterGroup.Motion)]
    public int Speed { get; set; } = 1;

    [ExtensionParameter("Mode", "")] public SampleMode Mode { get; set; }
    [ExtensionParameter("Seconds", "")] public bool ShowSeconds { get; set; } = true;
    [ExtensionParameter("Color", "")] public SKColor Color { get; set; } = SKColors.White;
    [ExtensionParameter("Entries", "")] public List<SampleEntry> Entries { get; set; } = [];
    [ExtensionParameter("State", "", ReadOnly = true)] public string State => "idle";

    [ExtensionParameter("Picky", "")]
    public string Picky
    {
        get => _picky;
        set => _picky = value == "no" ? throw new ArgumentException("Not this one") : value;
    }

    [ExtensionMethod("Faster", "")]
    public int Faster(int by = 1) => Speed += by;

    [ExtensionMethod("Break", "", Hidden = true)]
    public void Break() => throw new InvalidOperationException("Broken");
}
