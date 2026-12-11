using PixPlane;

namespace verpixeld.Services;

/// <summary>
///     The keys of a game (its "Controls" methods and their keyboard shortcuts) and how a controller button
///     reaches them. The same rules as the Studio's game-input.js: a game may bind PadA, PadStart, ... itself;
///     otherwise the button stands for the keyboard key every game already knows. For two players a game
///     binds Pad2A, Pad2Up, ...: the second controller then plays those; a game without them takes every
///     controller as the first one.
/// </summary>
public static class GamePadBindings
{
    public readonly record struct Binding(string Key, bool Down, string Method);

    private static readonly Dictionary<string, string> Alias = new(StringComparer.OrdinalIgnoreCase)
    {
        ["space"] = "Space", ["up"] = "ArrowUp", ["down"] = "ArrowDown", ["left"] = "ArrowLeft", ["right"] = "ArrowRight"
    };

    private static readonly Dictionary<string, string> Fallback = new()
    {
        ["PadA"] = "Space", ["PadB"] = "Escape", ["PadX"] = "Space", ["PadStart"] = "Enter", ["PadBack"] = "Escape",
        ["PadUp"] = "ArrowUp", ["PadDown"] = "ArrowDown", ["PadLeft"] = "ArrowLeft", ["PadRight"] = "ArrowRight"
    };

    /// <summary>The Studio's name of a button: PadA, PadLB, PadStart, PadUp, ...; Pad2A for the second player.</summary>
    public static string KeyOf(PadButtons button, int player = 1) => (player > 1 ? "Pad" + player : "Pad") + button;

    public static string Normalize(string raw)
    {
        var t = raw.Trim();
        if (t.Length == 0) return "";
        if (Alias.TryGetValue(t, out var mapped)) return mapped;
        return t.Length == 1 ? t.ToUpperInvariant() : t;
    }

    /// <summary>"Space|ArrowUp:up" → Space on press, ArrowUp on release.</summary>
    public static IEnumerable<Binding> Parse(string? shortcut, string method)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) yield break;
        foreach (var part in shortcut.Split('|'))
        {
            var bits = part.Trim().Split(':');
            var key = Normalize(bits[0]);
            if (key.Length == 0) continue;
            var down = bits.Length < 2 || !bits[1].Trim().Equals("up", StringComparison.OrdinalIgnoreCase);
            yield return new Binding(key, down, method);
        }
    }

    public static List<Binding> FromMethods(IEnumerable<(string Name, string? Category, string? Shortcut)> methods) =>
        [.. methods
            .Where(m => string.Equals(m.Category, "Controls", StringComparison.OrdinalIgnoreCase))
            .SelectMany(m => Parse(m.Shortcut, m.Name))];

    /// <summary>The methods a button of player 1, 2, ... calls when pressed (or released), each once.</summary>
    public static IEnumerable<string> Resolve(IReadOnlyList<Binding> bindings, PadButtons button, int player, bool down)
    {
        var own = KeyOf(button, player);
        var prefix = "Pad" + player;
        var playsOwn = player > 1 && bindings.Any(b => b.Key.StartsWith(prefix, StringComparison.Ordinal) && b.Key.Length > prefix.Length &&
                                                       char.IsUpper(b.Key[prefix.Length]));
        return Resolve(bindings, playsOwn ? own : KeyOf(button), down);
    }

    /// <summary>The methods a key press (or release) calls, each once.</summary>
    public static IEnumerable<string> Resolve(IReadOnlyList<Binding> bindings, string padKey, bool down)
    {
        var target = bindings.Any(b => b.Key == padKey) ? padKey : Fallback.GetValueOrDefault(padKey, padKey);
        return bindings.Where(b => b.Down == down && b.Key == target).Select(b => b.Method).Distinct();
    }
}
