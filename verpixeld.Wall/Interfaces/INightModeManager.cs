using verpixeld.Layout;

namespace verpixeld.Interfaces;

/// <summary>
///     Manages automatic brightness adjustment based on time schedules
/// </summary>
public interface INightModeManager : IDisposable
{
    /// <summary>
    ///     Gets the current configuration
    /// </summary>
    NightModeConfiguration GetConfiguration();

    /// <summary>
    ///     Updates the night mode configuration
    /// </summary>
    void UpdateConfiguration(NightModeConfiguration config);

    /// <summary>
    ///     Saves the current configuration to disk
    /// </summary>
    void SaveConfiguration();

    /// <summary>
    ///     Gets the current status
    /// </summary>
    (bool isActive, double currentBrightness, double targetBrightness, string mode) GetStatus();

    /// <summary>
    ///     Forces an immediate brightness check and application
    /// </summary>
    void ForceUpdate();

    /// <summary>
    ///     Forces an immediate brightness update without transition
    /// </summary>
    void ForceUpdateImmediate();

    /// <summary>
    ///     The wall was switched off by hand (audio panel). The schedule then leaves the brightness at 0
    ///     until the wall is switched on again (or something else sets a brightness).
    /// </summary>
    bool WallOff { get; set; }

    /// <summary>
    ///     Switches the wall off, or on again at the brightness of the schedule or, without one, the last
    ///     <see cref="OwnBrightness" />.
    /// </summary>
    void SwitchWall(bool on);

    /// <summary>The brightness last set by hand, for when the wall is switched on again.</summary>
    float OwnBrightness { get; set; }

    /// <summary>
    ///     Sets the brightness and keeps it until the schedule next changes between day and night. A wall that is
    ///     switched off stays dark and comes back with it.
    /// </summary>
    void Dim(double brightness);

    /// <summary>Switches the schedule on or off and keeps its times and levels.</summary>
    void SetEnabled(bool enabled);
}
