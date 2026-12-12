using System.Text.Json;
using verpixeld.Walls;

namespace verpixeld.Tests.Endpoints;

/// <summary>Favorites (list, rename, remove, duplicate rule, "is the current media a favorite") and radio stations.</summary>
[Collection(HostCollection.Name)]
public class FavoritesAndRadioEndpointsTests(HostFixture host)
{
    private async Task<List<JsonElement>> Favorites() =>
        (await host.GetJson("/api/favorites")).GetProperty("favorites").EnumerateArray().ToList();

    [Fact]
    public async Task Current_media_is_no_favorite_when_nothing_was_played()
    {
        var result = await host.GetJson("/api/favorites/current");

        Assert.True(result.Success());
        Assert.False(result.GetProperty("hasMedia").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("favoriteId").ValueKind);
    }

    [Fact]
    public async Task Favorite_add_rename_remove_and_no_duplicate_for_the_same_source()
    {
        var path = $"Videos/Bob's clip {Guid.NewGuid():N}.mp4";
        string? id = null;
        try
        {
            var added = await host.PostJson("/api/favorites", new { name = "First", type = 0, localPath = path });
            Assert.True(added.Success(), added.ToString());
            id = added.GetProperty("favorite").Str("id");
            Assert.False(string.IsNullOrEmpty(id));

            // Same source again: the existing entry is updated, not duplicated.
            var again = await host.PostJson("/api/favorites", new { name = "Second", type = 0, localPath = path });
            Assert.Equal(id, again.GetProperty("favorite").Str("id"));
            Assert.Single(await Favorites(), f => f.Str("id") == id);

            Assert.True((await host.Client.PutAsync($"/api/favorites/{id}?name={Uri.EscapeDataString("Jan's pick")}", null)).IsSuccessStatusCode);
            Assert.Equal("Jan's pick", (await Favorites()).Single(f => f.Str("id") == id).Str("name"));

            Assert.True((await host.Delete($"/api/favorites/{id}")).Success());
            Assert.DoesNotContain(await Favorites(), f => f.Str("id") == id);
            Assert.False((await host.Delete($"/api/favorites/{id}")).Success()); // already gone
            id = null;
        }
        finally
        {
            if (id != null) await host.Client.DeleteAsync($"/api/favorites/{id}");
        }
    }

    private async Task<List<JsonElement>> Stations() =>
        (await host.GetJson("/api/radio/stations")).GetProperty("stations").EnumerateArray().ToList();

    /// <summary>The stations come from the orchestrator; a change is there at once.</summary>
    [Fact]
    public async Task Radio_stations_follow_the_orchestrator()
    {
        var before = WallScope.Shared;
        try
        {
            var a = new SavedStation { Id = "a", Name = "Bob's FM", Url = "http://192.0.2.1/a" };
            var b = new SavedStation { Id = "b", Name = "Zwei", Url = "http://192.0.2.1/b" };
            WallScope.Update(new WallShared(null, before with { Stations = [a, b] }));
            Assert.Equal(["Bob's FM", "Zwei"], (await Stations()).Select(s => s.Str("name")));
            Assert.Contains("http://192.0.2.1/b", await host.Client.GetStringAsync("/api/radio/export"));

            WallScope.Update(new WallShared(null, before with { Stations = [b with { Name = "Two" }, a] }));
            Assert.Equal(["Two", "Bob's FM"], (await Stations()).Select(s => s.Str("name")));
        }
        finally
        {
            WallScope.Update(new WallShared(null, before));
        }
        Assert.Empty(await Stations());
    }
}
