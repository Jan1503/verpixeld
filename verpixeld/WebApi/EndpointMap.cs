using verpixeld.Configuration;
using verpixeld.Walls;

namespace verpixeld.WebApi;

/// <summary>Every API route of the program in one place, so the tests see the same ones as the real host.</summary>
public static class EndpointMap
{
    public static void MapVerpixeldEndpoints(this WebApplication app)
    {
        app.MapUtilityEndpoints();
        app.MapDisplayEndpointsWithContext();
        app.MapLayoutEndpoints();
        app.MapBrightnessEndpoints();
        app.MapNightModeEndpoints();
        app.MapScheduleEndpoints();
        app.MapMediaPlayerEndpoints();
        app.MapNetworkShareEndpoints();
        app.MapYouTubeEndpoints();
        app.MapFavoritesEndpoints();
        app.MapAudioEndpoints();
        app.MapRadioEndpoints();
        app.MapVisualizerEndpoints();
        app.MapSettingsEndpoints();
        app.MapOutputSettingsEndpoints();
        app.MapImageCorrectionEndpoints();
        app.MapNetworkConfigEndpoints();
        app.MapSeamEndpoints();
        app.MapLogEndpoints();
        app.MapAlertEndpoints();
        app.MapAiEndpoints();
        app.MapVoiceEndpoints();
        app.MapMusicSearchEndpoints();
        app.MapMusicQueueEndpoints();
        app.MapWeatherEndpoints();
        app.MapCameraEndpoints();
        app.MapImageEndpoints();
        app.MapPreviewEndpoints();
        app.MapNowPlayingEndpoints();
        app.MapHomeAssistantEndpoints();
        app.MapPanelHomeEndpoints();
        app.MapGeoEndpoints();
        app.MapPlaylistEndpoints();
        app.MapCanvasRotationEndpoints();
        app.MapWallEndpoints();
    }
}
