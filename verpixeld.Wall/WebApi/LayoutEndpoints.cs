using CanvasManagement;
using System.Text.Json;
using CanvasManagement.Interfaces;
using verpixeld.Interfaces;
using verpixeld.Layout;
using verpixeld.Services;

namespace verpixeld.WebApi;

/// <summary>
///     Layout management API endpoints
/// </summary>
[LogTag("API")]
public static class LayoutEndpoints
{
    /// <summary>Set when the endpoints are mapped; handlers in helper methods log through it too.</summary>
    private static ILogger Log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public static void MapLayoutEndpoints(this WebApplication app)
    {
        Log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(LayoutEndpoints));
        MapLayoutProfileEndpoints(app);
        MapCanvasEndpoints(app);
        MapSavedLayoutEndpoints(app);
    }

    private static void MapLayoutProfileEndpoints(WebApplication app)
    {
        var layoutManager = app.Services.GetRequiredService<IDisplayLayoutManager>();
        var contentManager = app.Services.GetRequiredService<ICanvasContentManager>();
        var scheduleManager = app.Services.GetRequiredService<ILayoutScheduleManager>();
        var rotationService = app.Services.GetRequiredService<CanvasRotationService>();
        var sceneTracker = app.Services.GetRequiredService<ILayoutLoaderService>();
        // Get available layout profiles
        app.MapGet("/api/layout/profiles", () =>
        {
            try
            {
                var profiles = Enum.GetValues<LayoutProfile>()
                    .Select(p => new
                    {
                        name = p.ToString().ToLower(),
                        displayName = p.ToString(),
                        description = DisplayLayoutManager.GetLayoutDescription(p)
                    });

                return Results.Json(new { success = true, data = profiles });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Get current layout
        app.MapGet("/api/layout/current", () =>
        {
            try
            {
                var canvases = layoutManager.GetAllCanvases()
                    .Select(c => new
                    {
                        name = c.Name,
                        width = c.Canvas.Width,
                        height = c.Canvas.Height
                    });

                return Results.Json(new
                {
                    success = true,
                    data = new
                    {
                        profile = layoutManager.CurrentProfile.ToString().ToLower(),
                        displayName = layoutManager.CurrentProfile.ToString(),
                        // the saved scene on display (loaded, or saved from the current state); null if none
                        scene = sceneTracker.CurrentLayoutName,
                        description = DisplayLayoutManager.GetLayoutDescription(layoutManager.CurrentProfile),
                        canvasCount = layoutManager.CanvasCount,
                        canvases
                    }
                });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Apply layout profile
        app.MapPost("/api/layout/apply/{profileName}", async (string profileName) =>
        {
            try
            {
                if (!Enum.TryParse<LayoutProfile>(profileName, true, out var profile))
                    return Results.Json(new
                    {
                        success = false,
                        error = $"Invalid layout profile '{profileName}'"
                    });

                Log.LogInformation("Applying layout: {Profile}", profile);

                // Clear active schedule - User is manually overriding
                scheduleManager.ClearActiveSchedule();

                // Stop all current content
                Log.LogInformation("Stopping all current content...");
                contentManager.StopAllContent();

                // Give extensions time to fully stop
                await Task.Delay(200);
                Log.LogInformation("All content stopped, applying new layout...");

                // A profile is a blank canvas structure, not a saved scene. Drop per-canvas rotation
                // playlists so Studio's Content pane (and later assigns) don't inherit the previous
                // layout's steps — same as loading a saved layout, which then re-imports from JSON.
                rotationService.ClearAll();

                // Apply new layout
                layoutManager.ApplyLayout(profile);
                sceneTracker.SetCurrentLayoutName(null); // a blank profile is no saved scene

                var prime = layoutManager.GetCanvas("Main")
                            ?? layoutManager.GetCanvas("Content")
                            ?? layoutManager.GetAllCanvases().FirstOrDefault().Canvas;
                Log.LogInformation("Layout applied successfully. Prime canvas: {Value}", prime != null);

                return Results.Json(new
                {
                    success = true,
                    data = new
                    {
                        profile = profile.ToString().ToLower(),
                        canvasCount = layoutManager.CanvasCount,
                        canvases = layoutManager.GetCanvasNames()
                    }
                });
            }
            catch (Exception ex)
            {
                Log.LogError("Error applying layout: {Message}", ex.Message);
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Get canvas list
        app.MapGet("/api/layout/canvases", () =>
        {
            try
            {
                var canvases = layoutManager.GetAllCanvases()
                    .Select(c => new
                    {
                        name = c.Name,
                        width = c.Canvas.Width,
                        height = c.Canvas.Height
                    });

                return Results.Json(new { success = true, data = canvases });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });
    }

    private static void MapCanvasEndpoints(WebApplication app)
    {
        var layoutManager = app.Services.GetRequiredService<IDisplayLayoutManager>();
        var contentManager = app.Services.GetRequiredService<ICanvasContentManager>();
        // Get all content (returns summary format expected by frontend)
        app.MapGet("/api/layout/content", () =>
        {
            try
            {
                var contents = contentManager.GetAllContents().ToList();
                var totalCanvases = layoutManager.CanvasCount;

                // In the format expected by the frontend: { contents: [...] }
                var contentList = contents.Select(c => new
                {
                    canvasName = c.CanvasName,
                    extensionName = c.ExtensionDisplayName,
                    startedAt = c.StartedAt
                }).ToList();

                var summary = new
                {
                    totalCanvases,
                    canvasesWithContent = contents.Count,
                    canvasesEmpty = totalCanvases - contents.Count,
                    contents = contentList
                };

                return Results.Json(new { success = true, data = summary });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

    }

    private static void MapSavedLayoutEndpoints(WebApplication app)
    {
        var canvasManager = app.Services.GetRequiredService<CanvasManager>();
        var layoutManager = app.Services.GetRequiredService<IDisplayLayoutManager>();
        var contentManager = app.Services.GetRequiredService<ICanvasContentManager>();
        var layoutStorage = app.Services.GetRequiredService<LayoutStorageManager>();
        var layoutLoader = app.Services.GetRequiredService<ILayoutLoaderService>();
        var scheduleManager = app.Services.GetRequiredService<ILayoutScheduleManager>();
        var rotationService = app.Services.GetRequiredService<CanvasRotationService>();
        // Get all saved layouts
        app.MapGet("/api/layout/saved", () =>
        {
            try
            {
                var layouts = layoutStorage!.GetAllLayouts();
                return Results.Json(new { success = true, data = layouts });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Save current layout
        app.MapPost("/api/layout/save", async (HttpContext context) =>
        {
            try
            {
                using var reader = new StreamReader(context.Request.Body);
                var body = await reader.ReadToEndAsync();
                var jsonDoc = JsonDocument.Parse(body);

                if (!jsonDoc.RootElement.TryGetProperty("name", out var nameElement))
                    return Results.Json(new { success = false, error = "Layout name is required" });

                var name = nameElement.GetString();
                if (string.IsNullOrEmpty(name))
                    return Results.Json(new { success = false, error = "Layout name cannot be empty" });

                var description = "";
                if (jsonDoc.RootElement.TryGetProperty("description", out var descElement))
                    description = descElement.GetString() ?? "";

                // Whether this layout should auto-load on startup. Was previously dropped here, so the default
                // flag never persisted and nothing was restored after a restart.
                var isDefault = jsonDoc.RootElement.TryGetProperty("isDefault", out var defElement) &&
                                defElement.ValueKind == JsonValueKind.True;

                // Whether this layout should re-apply its (current) brightness on load. Defaults to true, but
                // was previously never read — so unchecking "Apply this layout's brightness" had no effect.
                var overrideBrightness = true;
                if (jsonDoc.RootElement.TryGetProperty("overrideGlobalBrightness", out var ovEl))
                    overrideBrightness = ovEl.ValueKind != JsonValueKind.False;

                // "Include active filters": the wall-wide filter chain becomes part of the scene. Was offered by
                // the save dialogs but never read, so scenes never kept their filters.
                var includeFilters = jsonDoc.RootElement.TryGetProperty("includeFilters", out var incEl) &&
                                     incEl.ValueKind == JsonValueKind.True;

                Log.LogInformation("Saving layout '{Name}'... (default: {IsDefault}, applyBrightness: {OverrideBrightness})", name, isDefault, overrideBrightness);

                // Build saved layout from current state
                var savedLayout = new SavedLayout
                {
                    Name = name,
                    Description = description,
                    Profile = layoutManager.CurrentProfile.ToString(),
                    CreatedAt = DateTime.UtcNow,
                    IsDefault = isDefault,
                    OverrideGlobalBrightness = overrideBrightness,
                    GlobalBrightness = canvasManager.Brightness,
                    Canvases = new Dictionary<string, CanvasConfiguration>(),
                    Filters = includeFilters
                        ? canvasManager.GetFilters().Select(FilterFactory.Describe).ToList()
                        : new List<FilterConfiguration>()
                };

                // Get current content from content manager
                var contents = contentManager.GetAllContents();
                foreach (var content in contents)
                {
                    // What is shown for a while is not part of the scene.
                    if (content.CanvasName == ShowService.CanvasName) continue;

                    var canvasConfig = new CanvasConfiguration
                    {
                        ExtensionName = content.ExtensionDisplayName,
                        Configuration = content.Settings.Read()
                    };

                    // Capture the live canvas geometry/stacking so multi-canvas layouts (e.g. a second
                    // full-screen layer or an overlay) can be recreated on load even when the profile only
                    // defines a single base canvas.
                    var liveCanvas = canvasManager.GetCanvasByName(content.CanvasName);
                    if (liveCanvas != null)
                    {
                        canvasConfig.ZOrder = liveCanvas.ZOrder;
                        canvasConfig.Opacity = liveCanvas.Opacity;
                        canvasConfig.PanelColorBits = liveCanvas.PanelColorBits;
                        canvasConfig.Brightness = liveCanvas.Brightness;
                        canvasConfig.X = liveCanvas.XPos;
                        canvasConfig.Y = liveCanvas.YPos;
                        canvasConfig.Width = liveCanvas.Width;
                        canvasConfig.Height = liveCanvas.Height;
                        canvasConfig.IsOverlay = !(liveCanvas.XPos == 0 && liveCanvas.YPos == 0 &&
                                                   liveCanvas.Width == canvasManager.Width &&
                                                   liveCanvas.Height == canvasManager.Height);
                        canvasConfig.TransparentBackground = liveCanvas.TransparentBackground;
                        canvasConfig.Hidden = liveCanvas.IsHidden;
                        canvasConfig.Filters = liveCanvas.Filters.Select(FilterFactory.Describe).ToList();
                    }

                    // Persist this canvas's content rotation (if any) with the layout so it restores on load.
                    var rotation = rotationService.GetConfig(content.CanvasName);
                    if (rotation is { Steps.Count: > 0 }) canvasConfig.Rotation = rotation;

                    savedLayout.Canvases[content.CanvasName] = canvasConfig;
                }

                // Canvases without content are part of the scene too (an empty overlay, a canvas that only
                // carries effects): keep their geometry and effects. Host overlays are not part of scenes.
                foreach (var live in canvasManager.GetCanvasesByZOrder())
                {
                    if (savedLayout.Canvases.ContainsKey(live.Name) || SystemOverlayCanvases.IsSystem(live.Name) || live.Name == ShowService.CanvasName) continue;
                    savedLayout.Canvases[live.Name] = new CanvasConfiguration
                    {
                        ZOrder = live.ZOrder,
                        Opacity = live.Opacity,
                        PanelColorBits = live.PanelColorBits,
                        Brightness = live.Brightness,
                        X = live.XPos,
                        Y = live.YPos,
                        Width = live.Width,
                        Height = live.Height,
                        IsOverlay = !(live.XPos == 0 && live.YPos == 0 &&
                                      live.Width == canvasManager.Width && live.Height == canvasManager.Height),
                        TransparentBackground = live.TransparentBackground,
                        Hidden = live.IsHidden,
                        Filters = live.Filters.Select(FilterFactory.Describe).ToList()
                    };
                }

                layoutStorage!.SaveLayout(savedLayout);
                layoutLoader.SetCurrentLayoutName(savedLayout.Name);

                Log.LogInformation("Layout '{Name}' saved with {Count} canvas configurations", name, savedLayout.Canvases.Count);

                return Results.Json(new
                {
                    success = true,
                    data = new
                    {
                        name = savedLayout.Name,
                        description = savedLayout.Description,
                        profile = savedLayout.Profile,
                        contentCount = savedLayout.Canvases.Count,
                        createdAt = savedLayout.CreatedAt
                    }
                });
            }
            catch (Exception ex)
            {
                Log.LogError("Error saving layout: {Message}", ex.Message);
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Load saved layout
        app.MapPost("/api/layout/load/{layoutName}", async (string layoutName) =>
        {
            try
            {
                Log.LogInformation("Loading layout '{LayoutName}'...", layoutName);

                var layout = layoutStorage!.LoadLayout(layoutName);
                if (layout == null)
                    return Results.Json(new { success = false, error = $"Layout '{layoutName}' not found" });

                // Clear active schedule - User is manually overriding
                scheduleManager.ClearActiveSchedule();

                // Use the centralized layout loader service
                var result = await layoutLoader.LoadLayoutAsync(layout, "API");

                return Results.Json(new
                {
                    success = result.Success,
                    data = result.Success
                        ? new
                        {
                            name = layout.Name,
                            profile = layout.Profile,
                            loadedCount = result.CanvasesRestored,
                            totalCount = layout.Canvases.Count,
                            filtersRestored = result.FiltersRestored,
                            message = $"Layout '{layout.Name}' loaded successfully"
                        }
                        : null,
                    error = result.ErrorMessage
                });
            }
            catch (Exception ex)
            {
                Log.LogError("Error loading layout: {Message}", ex.Message);
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Delete saved layout
        app.MapDelete("/api/layout/saved/{layoutName}", (string layoutName) =>
        {
            try
            {
                var deleted = layoutStorage!.DeleteLayout(layoutName);
                if (!deleted)
                    return Results.Json(new { success = false, error = $"Layout '{layoutName}' not found" });

                Log.LogInformation("Layout '{LayoutName}' deleted", layoutName);
                if (string.Equals(layoutLoader.CurrentLayoutName, layoutName, StringComparison.Ordinal))
                    layoutLoader.SetCurrentLayoutName(null);
                return Results.Json(new { success = true, message = $"Layout '{layoutName}' deleted" });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Get specific saved layout
        app.MapGet("/api/layout/saved/{layoutName}", (string layoutName) =>
        {
            try
            {
                var layout = layoutStorage!.LoadLayout(layoutName);
                if (layout == null)
                    return Results.Json(new { success = false, error = $"Layout '{layoutName}' not found" });

                return Results.Json(new { success = true, data = layout });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Set layout as default
        app.MapPost("/api/layout/saved/{layoutName}/set-default", (string layoutName) =>
        {
            try
            {
                var layout = layoutStorage!.LoadLayout(layoutName);
                if (layout == null)
                    return Results.Json(new { success = false, error = $"Layout '{layoutName}' not found" });

                layoutStorage.SetDefaultLayout(layoutName);
                Log.LogInformation("Layout '{LayoutName}' set as default", layoutName);

                return Results.Json(new { success = true, message = $"Layout '{layoutName}' set as default" });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Clear default layout
        app.MapPost("/api/layout/saved/{layoutName}/clear-default", (string layoutName) =>
        {
            try
            {
                var defaultLayout = layoutStorage!.GetDefaultLayout();
                if (defaultLayout == null || defaultLayout.Name != layoutName)
                    return Results.Json(new { success = false, error = $"Layout '{layoutName}' is not the default" });

                layoutStorage.ClearDefaultLayout(layoutName);
                Log.LogInformation("Default layout cleared");

                return Results.Json(new { success = true, message = "Default layout cleared" });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });
    }
}
