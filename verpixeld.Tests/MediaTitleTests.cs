using verpixeld.MediaPlayer;
using Xunit;

namespace verpixeld.Tests;

public class MediaTitleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vp-title-" + Guid.NewGuid().ToString("N")[..8]);

    public MediaTitleTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp */ }
    }

    private string Write(string text, params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Jellyfin_folder_gives_the_title_without_ids()
    {
        var film = Write("x", "Movies", "Alles steht Kopf 2 (2024) [tmdbid-1022789]", "Alles.steht.Kopf.2.2024.[DE+EN].mkv");
        Assert.Equal("Alles steht Kopf 2 (2024)", MediaTitle.ForFile(film));
    }

    [Fact]
    public void Movie_nfo_wins()
    {
        var film = Write("x", "Movies", "Heat", "heat.1995.mkv");
        Write("<movie><title>Heat</title><year>1995</year></movie>", "Movies", "Heat", "movie.nfo");
        Assert.Equal("Heat (1995)", MediaTitle.ForFile(film));
    }

    [Fact]
    public void Episode_nfo_with_the_show()
    {
        var ep = Write("x", "TV", "Beavis", "Season 4", "S04E31.avi");
        Write("<episodedetails><title>The Great Cornholio</title><season>4</season><episode>31</episode></episodedetails>",
            "TV", "Beavis", "Season 4", "S04E31.nfo");
        Write("<tvshow><title>Beavis and Butt-Head</title></tvshow>", "TV", "Beavis", "tvshow.nfo");
        Assert.Equal("Beavis and Butt-Head – S04E31 – The Great Cornholio", MediaTitle.ForFile(ep));
    }

    [Fact]
    public void Episode_without_nfo_uses_the_show_folder()
    {
        var ep = Write("x", "TV", "Beavis and Butt-Head (1993) [tvdbid-78010]", "Season 4", "Beavis.S04E31.avi");
        Assert.Equal("Beavis and Butt-Head (1993) – S04E31", MediaTitle.ForFile(ep));
    }

    [Fact]
    public void Plain_file_gives_null()
    {
        var film = Write("x", "Unsorted", "some.release.name.mkv");
        Assert.Null(MediaTitle.ForFile(film));
    }
}
