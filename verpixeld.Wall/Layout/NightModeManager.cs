using System.Text.Json;
using CanvasManagement;
using verpixeld.Configuration;
using verpixeld.Interfaces;
using verpixeld.Services;

namespace verpixeld.Layout;

/// <summary>
///     Manages automatic brightness adjustment based on time schedules
/// </summary>
[LogTag("NIGHT MODE")]
public class NightModeManager : INightModeManager
{
    private readonly ILogger<NightModeManager> _log;

    private readonly CanvasManager _canvasManager;
    private readonly string _configPath;
    private readonly object _lock = new();
    private Timer? _checkTimer;
    private NightModeConfiguration _config;
    private bool _isTransitioning;

    // The mode last switched to, so the log says DAY/NIGHT once per switch and not on every correction.
    private string? _loggedMode;
    private volatile bool _wallOff;
    private (bool Night, double Brightness)? _dimmed;   // by Dim, for the rest of this day or night
    private volatile int _dims;   // a transition that began before ends

    public float OwnBrightness { get; set; } = 0.5f;

    public bool WallOff
    {
        get => _wallOff;
        set => _wallOff = value;
    }

    public void SwitchWall(bool on)
    {
        lock (_lock)
        {
            var isOn = _canvasManager.Brightness > 0.005f;
            if (on == isOn) return;
            if (on)
            {
                _wallOff = false;
                _canvasManager.Brightness = Math.Max(0.05f, _config.Enabled ? (float)Target(DateTime.Now) : OwnBrightness);
            }
            else
            {
                OwnBrightness = _canvasManager.Brightness;
                _wallOff = true;   // first: it ends a transition and keeps the schedule out
                _canvasManager.Brightness = 0f;
            }
        }
    }

    public void Dim(double brightness)
    {
        lock (_lock)
        {
            brightness = Math.Clamp(brightness, 0.01, 1);
            _dims++;
            _dimmed = (_config.IsNightModeActive(DateTime.Now), brightness);
            OwnBrightness = (float)brightness;
            if (!HeldOff()) _canvasManager.Brightness = (float)brightness;
        }
    }

    public void SetEnabled(bool enabled)
    {
        var c = GetConfiguration();
        if (c.Enabled == enabled) return;
        UpdateConfiguration(new NightModeConfiguration
        {
            Enabled = enabled, StartTime = c.StartTime, EndTime = c.EndTime, NightBrightness = c.NightBrightness,
            DayBrightness = c.DayBrightness, TransitionMinutes = c.TransitionMinutes, ActiveDays = [.. c.ActiveDays]
        });
    }

    /// <summary>What the schedule wants now, unless somebody dimmed the wall since it last changed.</summary>
    private double Target(DateTime now)
    {
        if (_dimmed is { } d && d.Night == _config.IsNightModeActive(now)) return d.Brightness;
        _dimmed = null;
        return _config.GetTargetBrightness(now);
    }

    /// <summary>
    ///     Switched off by hand and still dark: the schedule keeps out. A brightness set elsewhere since
    ///     (web UI, Home Assistant) counts as switched on again.
    /// </summary>
    private bool HeldOff()
    {
        if (!_wallOff) return false;
        if (_canvasManager.Brightness <= 0.005f) return true;
        _wallOff = false;
        return false;
    }

    public NightModeManager(CanvasManager canvasManager, ILogger<NightModeManager> log, string? configDirectory = null)
    {
        _log = log;
        _canvasManager = canvasManager ?? throw new ArgumentNullException(nameof(canvasManager));

        _configPath = configDirectory != null ? Path.Combine(configDirectory, "nightmode.json") : AppPaths.NightModeConfig;
        _config = LoadConfiguration();
        if (_canvasManager.Brightness > 0.01f) OwnBrightness = _canvasManager.Brightness;

        if (_config.Enabled)
            _log.LogInformation("Night mode {StartTime}-{EndTime}, day {DayBrightness:F2}, night {NightBrightness:F2}, transition {TransitionMinutes} min, days: {Days}",
                _config.StartTime, _config.EndTime, _config.DayBrightness, _config.NightBrightness, _config.TransitionMinutes,
                _config.ActiveDays.Count == 0 ? "all" : string.Join(", ", _config.ActiveDays));
        else
            _log.LogInformation("Night mode off");

        // First check after 5 s (the CanvasManager is ready by then), then every minute.
        _checkTimer = new Timer(CheckAndApplyBrightness, null, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
    }

    public void Dispose()
    {
        _checkTimer?.Dispose();
        _checkTimer = null;
    }

    /// <summary>
    ///     Save night mode configuration to disk
    /// </summary>
    public void SaveConfiguration()
    {
        try
        {
            _config.LastModified = DateTime.UtcNow;

            var options = new JsonSerializerOptions
            {
                WriteIndented = true
            };

            var json = JsonSerializer.Serialize(_config, options);
            FileHelper.AtomicWriteAllText(_configPath, json);

            _log.LogInformation("Configuration saved to {ConfigPath}", _configPath);
        }
        catch (Exception ex)
        {
            _log.LogError("Error saving configuration: {Message}", ex.Message);
            throw;
        }
    }

    /// <summary>
    ///     Get current configuration
    /// </summary>
    public NightModeConfiguration GetConfiguration()
    {
        lock (_lock)
        {
            return _config;
        }
    }

    /// <summary>
    ///     Update night mode configuration
    /// </summary>
    public void UpdateConfiguration(NightModeConfiguration newConfig)
    {
        lock (_lock)
        {
            _config = newConfig ?? throw new ArgumentNullException(nameof(newConfig));
            _dimmed = null;
            SaveConfiguration();

            // Immediately check and apply new settings
            CheckAndApplyBrightness(null);

            _log.LogInformation("Configuration updated. Enabled: {Enabled}", _config.Enabled);
        }
    }

    /// <summary>
    ///     Force an immediate brightness check and update
    /// </summary>
    public void ForceUpdate()
    {
        _log.LogInformation("Force update requested");
        CheckAndApplyBrightness(null);
    }

    /// <summary>
    ///     Force an immediate brightness update without transition (for testing)
    /// </summary>
    public void ForceUpdateImmediate()
    {
        lock (_lock)
        {
            _log.LogInformation("Force immediate update requested (bypassing transition)");

            if (!_config.Enabled)
            {
                _log.LogWarning("Night mode is disabled - cannot apply");
                return;
            }
            if (HeldOff())
            {
                _log.LogInformation("Wall is switched off - not applied");
                return;
            }

            var now = DateTime.Now;
            var targetBrightness = Target(now);
            var isNightMode = _config.IsNightModeActive(now);
            var mode = isNightMode ? "NIGHT" : "DAY";

            _log.LogInformation("Applying {Mode} mode brightness: {TargetBrightness:F2}", mode, targetBrightness);
            _canvasManager.Brightness = (float)targetBrightness;
            _log.LogInformation("Brightness immediately set to {TargetBrightness:F2}", targetBrightness);
        }
    }

    /// <summary>
    ///     Get current night mode status
    /// </summary>
    public (bool isActive, double currentBrightness, double targetBrightness, string mode) GetStatus()
    {
        lock (_lock)
        {
            var now = DateTime.Now;
            var isActive = _config.IsNightModeActive(now);
            var currentBrightness = _canvasManager.Brightness;
            var targetBrightness = Target(now);
            var mode = isActive ? "night" : "day";

            return (isActive, currentBrightness, targetBrightness, mode);
        }
    }

    /// <summary>
    ///     Load night mode configuration from disk
    /// </summary>
    private NightModeConfiguration LoadConfiguration()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath);
                var config = JsonSerializer.Deserialize<NightModeConfiguration>(json);
                if (config != null)
                {
                    _log.LogInformation("Configuration loaded from {ConfigPath}", _configPath);
                    return config;
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogError("Error loading configuration: {Message}", ex.Message);
        }

        _log.LogInformation("Using default configuration");
        return new NightModeConfiguration();
    }

    /// <summary>
    ///     Check current time and apply appropriate brightness
    /// </summary>
    private void CheckAndApplyBrightness(object? state)
    {
        if (_isTransitioning)
        {
            _log.LogDebug("Skipping check - transition in progress");
            return;
        }

        lock (_lock)
        {
            _log.LogDebug("Checking brightness at {Now:HH:mm:ss}, enabled: {Enabled}", DateTime.Now, _config.Enabled);

            if (!_config.Enabled)
            {
                _log.LogDebug("Skipping - night mode disabled");
                return;
            }
            if (HeldOff())
            {
                _log.LogDebug("Wall is switched off on the panel - schedule waits");
                return;
            }

            var now = DateTime.Now;
            var targetBrightness = Target(now);
            var currentBrightness = _canvasManager.Brightness;
            var isNightMode = _config.IsNightModeActive(now);
            var mode = isNightMode ? "NIGHT" : "DAY";

            _log.LogDebug("{Mode} ({StartTime} - {EndTime}): brightness {CurrentBrightness:F2}, target {TargetBrightness:F2}",
                mode, _config.StartTime, _config.EndTime, currentBrightness, targetBrightness);

            // Check if we need to adjust brightness
            if (Math.Abs(currentBrightness - targetBrightness) > 0.01)
            {
                // One line when the schedule really switches; corrections in between only at Debug.
                if (mode != _loggedMode)
                {
                    _loggedMode = mode;
                    _log.LogInformation("{Mode} mode: brightness {CurrentBrightness:F2} -> {TargetBrightness:F2}{Over}", mode,
                        currentBrightness, targetBrightness,
                        _config.TransitionMinutes > 0 ? $" over {_config.TransitionMinutes} min" : "");
                }
                else
                {
                    _log.LogDebug("{Mode} mode: adjusting brightness {CurrentBrightness:F2} -> {TargetBrightness:F2}", mode,
                        currentBrightness, targetBrightness);
                }

                if (_config.TransitionMinutes > 0)
                    _ = TransitionBrightnessAsync(currentBrightness, targetBrightness, _config.TransitionMinutes);
                else
                    _canvasManager.Brightness = (float)targetBrightness;
            }
            else
            {
                _log.LogDebug("Brightness already at target - no adjustment needed");
            }
        }
    }

    /// <summary>
    ///     Gradually transition brightness over time
    /// </summary>
    private async Task TransitionBrightnessAsync(double from, double to, int durationMinutes)
    {
        _isTransitioning = true;
        var dims = _dims;

        try
        {
            var steps = durationMinutes * 6; // 6 steps per minute (every 10 seconds)
            var stepDelay = TimeSpan.FromSeconds(10);
            var stepSize = (to - from) / steps;

            _log.LogDebug("Starting transition: {From:F2} -> {To:F2} over {DurationMinutes} minutes ({Steps} steps)", from, to, durationMinutes, steps);

            for (var i = 1; i <= steps; i++)
            {
                if (_wallOff || _dims != dims)
                {
                    _log.LogInformation("Transition stopped: the wall was {What}", _wallOff ? "switched off" : "dimmed by hand");
                    break;
                }
                var newBrightness = from + stepSize * i;
                _canvasManager.Brightness = (float)newBrightness;

                if (i % 6 == 0 || i == steps) // Log every minute and at the end
                    _log.LogDebug("Transition progress: {NewBrightness:F2} ({I}/{Steps})", newBrightness, i, steps);

                await Task.Delay(stepDelay);
            }

            _log.LogDebug("Transition complete: {To:F2}", to);
        }
        catch (Exception ex)
        {
            _log.LogError("Error during transition: {Message}", ex.Message);
        }
        finally
        {
            _isTransitioning = false;
        }
    }
}
