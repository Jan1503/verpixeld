using System.Collections.Concurrent;
using System.Globalization;

namespace verpixeld.Common;

/// <summary>One Home Assistant entity as last reported, with every attribute as text.</summary>
public readonly record struct HaState(
    string EntityId,
    string State,
    string? Unit,
    string? FriendlyName,
    string? Icon,
    string? DeviceClass,
    DateTime? LastChangedUtc,
    IReadOnlyDictionary<string, string> Attributes)
{
    public string? Attribute(string key) => Attributes.TryGetValue(key, out var value) ? value : null;
}

/// <summary>The last known state of every entity, readable from any thread.</summary>
public sealed class HaStates
{
    private readonly ConcurrentDictionary<string, HaState> _states = new(StringComparer.OrdinalIgnoreCase);

    public bool TryGet(string entityId, out HaState state)
    {
        if (!string.IsNullOrWhiteSpace(entityId)) return _states.TryGetValue(entityId, out state);
        state = default;
        return false;
    }

    public IReadOnlyList<HaState> All() => _states.Values.OrderBy(s => s.EntityId, StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>A numeric attribute such as a light's brightness.</summary>
    public bool TryNumber(string entityId, string attribute, out double value)
    {
        value = 0;
        return TryGet(entityId, out var s) &&
               double.TryParse(s.Attribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    internal void Set(HaState state) => _states[state.EntityId] = state;

    internal void Clear() => _states.Clear();
}
