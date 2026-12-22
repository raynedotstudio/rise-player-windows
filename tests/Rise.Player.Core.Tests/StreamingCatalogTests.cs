using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class StreamingCatalogTests
{
    private const string TrackId = "1111111111111111111111";
    private const string AlbumId = "2222222222222222222222";
    private const string ArtistId = "3333333333333333333333";

    [TestMethod]
    public void FurtherResults_FollowInOrderWithoutRepeatsOrUnreadablePages()
    {
        static StreamingSearchResults Page(params string[] ids) => new()
        {
            Albums = ids.Select(id => new StreamingHomeItem(id, id, "", null, null, null, default, 0, 0, StreamingItemKind.Album, StreamingProvider.AppleMusic)).ToArray(),
        };

        var further = StreamingSearchResults.Further(Page("1", "2").Albums, [Page("2", "3"), null, Page("3", "4")], SearchCategory.Albums);

        CollectionAssert.AreEqual(new[] { "3", "4" }, further.Select(item => item.Id).ToArray());
        Assert.AreEqual(0, Page("1").Of(SearchCategory.Songs).Count);
        Assert.AreEqual(0, Page("1").Of(SearchCategory.All).Count);
    }

    [TestMethod]
    public void AppleSearch_ReadsEveryKindAndLeavesOutSongsThatCannotPlay()
    {
        const string json = """
            { "results": {
              "songs": { "data": [
                { "id": "1", "type": "songs", "attributes": { "name": "Song", "artistName": "Band", "albumName": "Record", "durationInMillis": 1000, "playParams": { "id": "1", "kind": "song" } } },
                { "id": "2", "type": "songs", "attributes": { "name": "Unavailable", "artistName": "Band" } } ] },
              "albums": { "data": [ { "id": "3", "type": "albums", "attributes": { "name": "Record", "artistName": "Band", "releaseDate": "2020-01-02", "trackCount": 9 } } ] },
              "artists": { "data": [ { "id": "4", "type": "artists", "attributes": { "name": "Band" } } ] },
              "music-videos": { "data": [ { "id": "5", "type": "music-videos", "attributes": { "name": "Clip", "artistName": "Band" } } ] },
              "playlists": { "data": [ { "id": "pl.6", "type": "playlists", "attributes": { "name": "Band Essentials", "curatorName": "Apple Music" } } ] } } }
            """;

        var results = AppleMusicCatalogParser.ParseSearch(json, "gb");

        var song = results.Songs.Single();
        Assert.AreEqual("Record", song.Album);
        Assert.AreEqual("https://music.apple.com/gb/song/1", song.ExternalUrl);
        Assert.AreEqual(9, results.Albums.Single().TrackCount);
        Assert.AreEqual(StreamingItemKind.Artist, results.Artists.Single().Kind);
        Assert.AreEqual(StreamingItemKind.MusicVideo, results.Videos.Single().Kind);
        Assert.AreEqual("Apple Music", results.Playlists.Single().Subtitle);
    }

    [TestMethod]
    public void AppleSearch_IsEmptyForAnUnreadableResponse()
    {
        Assert.AreEqual(0, AppleMusicCatalogParser.ParseSearch("<html>", "us").Songs.Count);
        Assert.AreEqual(0, AppleMusicCatalogParser.ParseSearch("{}", "us").Albums.Count);
    }

    [TestMethod]
    public void AppleArtistViews_ReadsEachViewAndItsNextPage()
    {
        const string json = """
            { "data": [ { "id": "9", "type": "artists", "views": {
              "singles": { "next": "/v1/catalog/us/artists/9/view/singles?offset=25", "data": [ { "id": "1", "type": "albums", "attributes": { "name": "One - Single", "artistName": "Band" } } ] },
              "featured-playlists": { "data": [ { "id": "pl.1", "type": "playlists", "attributes": { "name": "Essentials" } } ] } } } ] }
            """;

        var views = AppleMusicCatalogParser.ParseArtistViews(json, "us");

        Assert.IsNotNull(views);
        Assert.AreEqual("/v1/catalog/us/artists/9/view/singles?offset=25", views["singles"].Next);
        Assert.AreEqual("One - Single", views["singles"].Items.Single().Title);
        Assert.IsNull(views["featured-playlists"].Next);
        Assert.IsNull(AppleMusicCatalogParser.ParseArtistViews("""{ "data": [] }""", "us"));
    }

    [TestMethod]
    public void AppleAlbumSongs_AreKeyedByAlbumWithoutVideos()
    {
        const string json = """
            { "data": [ { "id": "7", "type": "albums", "relationships": { "tracks": { "data": [
              { "id": "1", "type": "songs", "attributes": { "name": "A", "playParams": { "id": "1" } } },
              { "id": "2", "type": "music-videos", "attributes": { "name": "A (Video)" } } ] } } } ] }
            """;

        Assert.AreEqual("A", AppleMusicCatalogParser.ParseAlbumSongs(json, "us")["7"].Single().Title);
    }

    [TestMethod]
    public void SpotifySearch_UnwrapsEveryKind()
    {
        const string json = $$"""
            { "data": { "searchV2": {
              "tracksV2": { "items": [
                { "item": { "data": { "uri": "spotify:track:{{TrackId}}", "name": "Song", "duration": { "totalMilliseconds": 2000 }, "playability": { "playable": true },
                    "albumOfTrack": { "name": "Record", "coverArt": { "sources": [ { "url": "small", "width": 64 }, { "url": "large", "width": 640 } ] } },
                    "artists": { "items": [ { "profile": { "name": "Band" } } ] } } } },
                { "item": { "data": { "uri": "spotify:track:{{AlbumId}}", "name": "Blocked", "playability": { "playable": false } } } } ] },
              "albumsV2": { "items": [ { "__typename": "AlbumResponseWrapper", "data": { "uri": "spotify:album:{{AlbumId}}", "name": "Record", "date": { "year": 2019 }, "artists": { "items": [ { "profile": { "name": "Band" } } ] } } } ] },
              "artists": { "items": [ { "data": { "uri": "spotify:artist:{{ArtistId}}", "profile": { "name": "Band" } } } ] },
              "playlists": { "items": [ { "data": { "uri": "spotify:playlist:{{AlbumId}}", "name": "This Is Band", "ownerV2": { "data": { "name": "Spotify" } } } } ] } } } }
            """;

        var results = SpotifySearchParser.ParseSearch(json);

        var song = results.Songs.Single();
        Assert.AreEqual("Record", song.Album);
        Assert.AreEqual("large", song.ArtworkUrl);
        Assert.AreEqual($"spotify:track:{TrackId}", song.QueuePath);
        Assert.AreEqual(2019u, results.Albums.Single().Year);
        Assert.AreEqual($"https://open.spotify.com/artist/{ArtistId}", results.Artists.Single().ExternalUrl);
        Assert.AreEqual("This Is Band", results.Playlists.Single().Title);
        Assert.AreEqual(AlbumId, SpotifySearchParser.FindAlbumId(json, "record", "Band"));
    }

    [TestMethod]
    public void SpotifyArtist_ReadsOverviewAndReleases()
    {
        const string overview = $$"""
            { "data": { "artistUnion": {
              "profile": { "name": "Band", "playlistsV2": { "items": [ { "data": { "uri": "spotify:playlist:{{AlbumId}}", "name": "Our picks" } } ] } },
              "discography": {
                "latest": { "uri": "spotify:album:{{AlbumId}}", "name": "Newest", "date": { "year": 2026 } },
                "topTracks": { "items": [ { "track": { "uri": "spotify:track:{{TrackId}}", "name": "Hit" } } ] } },
              "relatedContent": { "appearsOn": { "items": [ { "releases": { "items": [ { "uri": "spotify:album:{{TrackId}}", "name": "Other", "artists": { "items": [ { "profile": { "name": "Friend" } } ] } } ] } } ] } },
              "relatedMusicVideos": { "items": [ { "data": { "uri": "spotify:track:{{ArtistId}}", "name": "Hit (Video)", "artists": { "items": [ { "profile": { "name": "Band" } } ] } } } ] } } } }
            """;
        const string releases = $$"""
            { "data": { "artistUnion": { "discography": { "all": { "totalCount": 3, "items": [
              { "releases": { "items": [ { "uri": "spotify:album:{{AlbumId}}", "name": "LP", "type": "ALBUM", "date": { "isoString": "2021-05-01T00:00:00Z" }, "tracks": { "totalCount": 12 } } ] } },
              { "releases": { "items": [ { "uri": "spotify:album:{{TrackId}}", "name": "Short", "type": "EP" } ] } },
              { "releases": { "items": [] } } ] } } } } }
            """;
        var artist = new StreamingArtistRef(StreamingProvider.Spotify, ArtistId, "Band");

        var page = SpotifyArtistParser.ParseOverview(overview, artist);
        var discography = SpotifyArtistParser.ParseReleases(releases, "Band");

        Assert.IsNotNull(page);
        Assert.AreEqual("Hit", page.TopSongs.Single().Title);
        Assert.AreEqual("Newest", page.LatestRelease?.Title);
        Assert.AreEqual("Our picks", page.Playlists.Single().Title);
        Assert.AreEqual("Friend", page.AppearsOn.Single().Subtitle);
        Assert.IsTrue(page.MusicVideos.Single().ToTrack() is { IsVideo: true, SpotifyId: null });
        Assert.AreEqual(3, discography.TotalCount);
        CollectionAssert.AreEqual(new[] { SpotifyReleaseType.Album, SpotifyReleaseType.Single }, discography.Releases.Select(r => r.Type).ToArray());
        Assert.AreEqual("Band", discography.Releases[0].Item.Subtitle);
        Assert.AreEqual(12, discography.Releases[0].Item.TrackCount);
        Assert.IsNull(SpotifyArtistParser.ParseOverview("""{ "data": { "artistUnion": null } }""", artist));
    }

    [TestMethod]
    public void SpotifyAlbumSongs_TakeTheAlbumsNameAndCover()
    {
        const string json = $$"""
            { "data": { "albumUnion": { "name": "Record", "coverArt": { "sources": [ { "url": "cover", "width": 300 } ] },
              "tracksV2": { "items": [ { "track": { "uri": "spotify:track:{{TrackId}}", "name": "Song" } } ] } } } }
            """;

        var song = SpotifyCatalogParser.ParseAlbumSongs(json).Single();

        Assert.AreEqual("Record", song.Album);
        Assert.AreEqual("cover", song.ArtworkUrl);
        Assert.AreEqual(TrackId, song.ToTrack().SpotifyId);
    }

    [TestMethod]
    public void WebPlayerScript_FindsPageScriptsAndQueryHashes()
    {
        var hash = new string('a', 64);
        const string main = """x=1;u.u=e=>""+(({44:"xpui-routes-search",71:"xpui-routes-artist",9:"dwp"})[e]||e)+"."+({44:"57c7d794",71:"7c508a16",9:"0"})[e]+".js",u.miniCssF=1""";

        var scripts = SpotifyWebPlayerScript.FindPageScripts(main, "xpui-routes-artist", "xpui-routes-search", "missing");

        CollectionAssert.AreEquivalent(new[]
        {
            "https://open.spotifycdn.com/cdn/build/web-player/xpui-routes-artist.7c508a16.js",
            "https://open.spotifycdn.com/cdn/build/web-player/xpui-routes-search.57c7d794.js"
        }, scripts.ToArray());
        Assert.AreEqual(hash, SpotifyWebPlayerScript.ReadQueryHashes($"new a.l(\"searchDesktop\",\"query\",\"{hash}\",null)")["searchDesktop"]);
        Assert.AreEqual(0, SpotifyWebPlayerScript.FindPageScripts("nothing here", "xpui-routes-artist").Count);
    }
}
