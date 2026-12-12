using SkiaSharp;
using verpixeld.MediaPlayer;
using Xunit;

namespace verpixeld.Tests;

public class MediaCoverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vp-cover-" + Guid.NewGuid().ToString("N")[..8]);

    public MediaCoverTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp */ }
    }

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1, 2, 3]);
        return path;
    }

    [Fact]
    public void Jellyfin_folder_picture_comes_first()
    {
        var film = Touch("Movies", "Heat (1995)", "Heat (1995).mkv");
        var own = Touch("Movies", "Heat (1995)", "Heat (1995)-poster.jpg");
        Assert.Equal(own, MediaCover.FindNextTo(film));
        var folder = Touch("Movies", "Heat (1995)", "folder.jpg");
        Assert.Equal(folder, MediaCover.FindNextTo(film));
    }

    [Fact]
    public void Logo_when_there_is_no_folder_picture()
    {
        var film = Touch("Movies", "Up", "Up.mkv");
        Touch("Movies", "Up", "poster.jpg");
        var logo = Touch("Movies", "Up", "logo.png");
        Assert.Equal(logo, MediaCover.FindNextTo(film));
    }

    [Fact]
    public void Folder_picture_any_case()
    {
        var film = Touch("Movies", "Alien", "alien.mp4");
        var folder = Touch("Movies", "Alien", "Folder.JPG");
        Assert.Equal(folder, MediaCover.FindNextTo(film));
    }

    [Fact]
    public void Series_episode_takes_the_season_then_the_show_picture()
    {
        var ep = Touch("TV", "Beavis", "Season 4", "S04E31.avi");
        var show = Touch("TV", "Beavis", "poster.jpg");
        Assert.Equal(show, MediaCover.FindNextTo(ep));
        var season = Touch("TV", "Beavis", "season04-poster.jpg");
        Assert.Equal(season, MediaCover.FindNextTo(ep));
        // Jellyfin's show picture wins.
        var jelly = Touch("TV", "Beavis", "folder.jpg");
        Assert.Equal(jelly, MediaCover.FindNextTo(ep));
    }

    [Fact]
    public void Album_without_folder_picture_takes_the_front_scan()
    {
        var album = Path.Combine(_root, "Music", "Deep Dance 43");
        var track = Touch("Music", "Deep Dance 43", "01 - Mix.mp3");
        Touch("Music", "Deep Dance 43", "Twilightnzb.jpg");
        Touch("Music", "Deep Dance 43", "Cover", "Deep Dance 43 - Back1.jpg");
        Assert.Null(MediaCover.FindForFolder(album));
        Assert.Null(MediaCover.FindFrontScan(album));
        var front = Touch("Music", "Deep Dance 43", "Cover", "Deep Dance 43 - Front.jpg");
        Assert.Equal(front, MediaCover.FindFrontScan(album));
        Assert.Equal(track, MediaCover.FirstTrack(album));
    }

    [Fact]
    public void First_track_looks_into_cd_folders_only()
    {
        Touch("Music", "Artist", "Album", "01.mp3");
        Assert.Null(MediaCover.FirstTrack(Path.Combine(_root, "Music", "Artist")));
        var cd1 = Touch("Music", "Box", "CD1", "01.mp3");
        Touch("Music", "Box", "CD2", "01.mp3");
        Assert.Equal(cd1, MediaCover.FirstTrack(Path.Combine(_root, "Music", "Box")));
    }

    [Fact]
    public async Task Everyone_asking_for_a_title_gets_the_same_picture()
    {
        var film = Touch("Movies", "Once", "once.mkv");
        using (var bmp = new SKBitmap(40, 60))
        using (var data = bmp.Encode(SKEncodedImageFormat.Jpeg, 80))
            File.WriteAllBytes(Path.Combine(_root, "Movies", "Once", "folder.jpg"), data.ToArray());

        var asked = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => MediaCover.FindAsync(film))));

        Assert.StartsWith("data:image/jpeg", asked[0]);
        Assert.All(asked, a => Assert.Same(asked[0], a));
    }

    [Fact]
    public void Film_frames_are_scaled_before_they_are_collected()
    {
        var args = MediaCover.FrameArgs("film.mkv", 30, 600);
        Assert.Contains("scale='min(600,iw)':-2,thumbnail", args);
        Assert.Contains("-threads 2", args[..args.IndexOf("-i ", StringComparison.Ordinal)]);
    }

    [Fact]
    public void Nothing_there_gives_null()
    {
        var film = Touch("Movies", "Plain", "plain.mkv");
        Assert.Null(MediaCover.FindNextTo(film));
    }
}
