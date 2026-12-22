using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AppleMusicApiParserTests
{
    [TestMethod]
    public void ParseTracks_ReadsCatalogSongsAndNextPage()
    {
        const string json = """
            {
              "next": "/v1/catalog/us/playlists/pl.abc/tracks?offset=100",
              "data": [
                {
                  "id": "1499378115",
                  "type": "songs",
                  "attributes": {
                    "name": "Alone Again",
                    "artistName": "The Weeknd",
                    "albumName": "After Hours",
                    "durationInMillis": 250051,
                    "artwork": { "url": "https://is1-ssl.mzstatic.com/image/{w}x{h}bb.jpg" },
                    "previews": [ { "url": "https://audio.example/preview.m4a" } ],
                    "playParams": { "id": "1499378115", "kind": "song" }
                  }
                }
              ]
            }
            """;

        var page = AppleMusicApiParser.ParseTracks(json);

        Assert.AreEqual("/v1/catalog/us/playlists/pl.abc/tracks?offset=100", page.Next);
        Assert.AreEqual(1, page.Tracks.Count);
        var track = page.Tracks[0];
        Assert.AreEqual("Alone Again", track.Title);
        Assert.AreEqual("The Weeknd", track.Artist);
        Assert.AreEqual("After Hours", track.Album);
        Assert.AreEqual("1499378115", track.AppleMusicId);
        Assert.AreEqual("https://is1-ssl.mzstatic.com/image/600x600bb.jpg", track.ArtworkUrl);
        Assert.AreEqual("https://audio.example/preview.m4a", track.PreviewUrl);
        Assert.AreEqual(250051, (int)track.Duration.TotalMilliseconds);
    }

    [TestMethod]
    public void ParseTracks_PrefersCatalogIdForLibrarySongs()
    {
        const string json = """
            { "data": [ { "id": "i.abc", "type": "library-songs", "attributes": {
                "name": "Song", "artistName": "Artist",
                "playParams": { "id": "i.abc", "kind": "song", "isLibrary": true, "catalogId": "42" } } } ] }
            """;

        var track = AppleMusicApiParser.ParseTracks(json).Tracks[0];

        Assert.AreEqual("42", track.AppleMusicId);
    }

    [TestMethod]
    public void ParseTracks_UsesLibraryIdForUploadsWithoutCatalogId()
    {
        const string json = """
            { "data": [ { "id": "i.upload", "type": "library-songs", "attributes": {
                "name": "Home Demo", "artistName": "Me",
                "playParams": { "id": "i.upload", "kind": "song", "isLibrary": true } } } ] }
            """;

        Assert.AreEqual("i.upload", AppleMusicApiParser.ParseTracks(json).Tracks[0].AppleMusicId);
    }

    [TestMethod]
    public void ParseTracks_KeepsUnplayableSongsWithoutAnId()
    {
        const string json = """
            { "data": [ { "id": "7", "type": "songs", "attributes": { "name": "Region Locked", "artistName": "A" } } ] }
            """;

        var track = AppleMusicApiParser.ParseTracks(json).Tracks[0];

        Assert.IsNull(track.AppleMusicId);
    }

    [TestMethod]
    public void ParseTracks_SkipsMusicVideosAndUnnamedEntries()
    {
        const string json = """
            { "data": [
              { "id": "1", "type": "music-videos", "attributes": { "name": "Video" } },
              { "id": "2", "type": "songs", "attributes": { "name": "" } }
            ] }
            """;

        var page = AppleMusicApiParser.ParseTracks(json);

        Assert.AreEqual(0, page.Tracks.Count);
        Assert.IsNull(page.Next);
    }

    [TestMethod]
    public void ParseTracks_MalformedJsonGivesAnEmptyPage()
    {
        Assert.AreSame(AppleMusicTrackPage.Empty, AppleMusicApiParser.ParseTracks("{ not json"));
    }

    [TestMethod]
    public void ParsePlaylist_ReadsCatalogPlaylistWithEditorialNotes()
    {
        const string json = """
            { "data": [ { "id": "pl.abc", "type": "playlists", "attributes": {
                "name": "Today's Hits", "curatorName": "Apple Music Hits",
                "editorialNotes": { "short": "The biggest songs.", "standard": "The <b>biggest</b> songs<br />right now &amp; always." },
                "artwork": { "url": "https://img.example/{w}x{h}bb.jpg" } } } ] }
            """;

        var details = AppleMusicApiParser.ParsePlaylist(json);

        Assert.IsNotNull(details);
        Assert.AreEqual("Today's Hits", details.Name);
        Assert.AreEqual("Apple Music Hits", details.Curator);
        Assert.AreEqual("The biggest songs\nright now & always.", details.Description);
        Assert.AreEqual("https://img.example/600x600bb.jpg", details.ArtworkUrl);
    }

    [TestMethod]
    public void ParsePlaylist_PrefersTheLibraryPlaylistsOwnDescription()
    {
        const string json = """
            { "data": [ { "id": "p.abc", "type": "library-playlists", "attributes": {
                "name": "Road Trip", "description": { "standard": "Songs for the drive." } } } ] }
            """;

        var details = AppleMusicApiParser.ParsePlaylist(json);

        Assert.IsNotNull(details);
        Assert.AreEqual("Songs for the drive.", details.Description);
        Assert.IsNull(details.ArtworkUrl);
    }

    [TestMethod]
    [DataRow("{ \"data\": [] }")]
    [DataRow("{ broken")]
    public void ParsePlaylist_IsNullWithoutAPlaylist(string json)
    {
        Assert.IsNull(AppleMusicApiParser.ParsePlaylist(json));
    }

    [TestMethod]
    public void ParseStation_ReadsTheStationAsOnePlayableItem()
    {
        const string json = """
            { "data": [ { "id": "ra.985484166", "type": "stations", "attributes": {
                "name": "Chill Radio",
                "artwork": { "url": "https://is1-ssl.mzstatic.com/image/thumb/{w}x{h}bb.jpg" } } } ] }
            """;

        var station = AppleMusicApiParser.ParseStation(json);

        Assert.IsNotNull(station);
        Assert.AreEqual("Chill Radio", station.Title);
        Assert.AreEqual("ra.985484166", station.AppleMusicId);
        Assert.AreEqual("https://is1-ssl.mzstatic.com/image/thumb/600x600bb.jpg", station.ArtworkUrl);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("not json")]
    [DataRow("""{ "data": [ { "id": "pl.abc", "type": "playlists", "attributes": { "name": "x" } } ] }""")]
    public void ParseStation_IsNullWithoutAStation(string json)
    {
        Assert.IsNull(AppleMusicApiParser.ParseStation(json));
    }

    [TestMethod]
    public void ParseAlbums_ReadsAlbumsAndMarksSinglesAndEps()
    {
        const string json = """
            { "next": "/v1/catalog/us/artists/1/albums?offset=100", "data": [
              { "id": "10", "type": "albums", "attributes": { "name": "Rumours", "artistName": "Fleetwood Mac",
                "url": "https://music.apple.com/us/album/rumours/10", "releaseDate": "1977-02-04", "trackCount": 11,
                "contentRating": "clean", "artwork": { "url": "https://a/{w}x{h}bb.jpg" } } },
              { "id": "11", "type": "albums", "attributes": { "name": "Dreams - EP", "artistName": "Fleetwood Mac",
                "url": "https://music.apple.com/us/album/dreams/11", "trackCount": 3 } },
              { "id": "12", "type": "albums", "attributes": { "name": "Go Your Own Way", "isSingle": true,
                "url": "https://music.apple.com/us/album/go/12", "trackCount": 1 } } ] }
            """;

        var (albums, next) = AppleMusicApiParser.ParseAlbums(json);

        Assert.AreEqual(3, albums.Count);
        Assert.AreEqual("Rumours", albums[0].Title);
        Assert.AreEqual(1977u, albums[0].Year);
        Assert.AreEqual(11, albums[0].TrackCount);
        Assert.IsTrue(albums[0].IsClean);
        Assert.IsFalse(albums[0].IsSingle);
        Assert.AreEqual("https://a/600x600bb.jpg", albums[0].ArtworkUrl);
        Assert.IsTrue(albums[1].IsSingle);
        Assert.IsTrue(albums[2].IsSingle);
        Assert.AreEqual("/v1/catalog/us/artists/1/albums?offset=100", next);
    }

    [TestMethod]
    public void ParseAlbumArtistId_ReadsTheFirstArtist()
    {
        const string json = """
            { "data": [ { "id": "10", "type": "albums", "relationships": { "artists": { "data": [ { "id": "158038", "type": "artists" } ] } } } ] }
            """;

        Assert.AreEqual("158038", AppleMusicApiParser.ParseAlbumArtistId(json));
        Assert.IsNull(AppleMusicApiParser.ParseAlbumArtistId("{}"));
    }

    [TestMethod]
    public void ParseArtistSearch_MatchesTheExactArtistName()
    {
        const string json = """
            { "results": { "artists": { "data": [
              { "id": "1", "attributes": { "name": "Fleetwood Mac Tribute" } },
              { "id": "158038", "attributes": { "name": "Fleetwood Mac" } } ] } } }
            """;

        Assert.AreEqual("158038", AppleMusicApiParser.ParseArtistSearch(json, "fleetwood mac"));
        Assert.IsNull(AppleMusicApiParser.ParseArtistSearch(json, "Stevie Nicks"));
    }

    [TestMethod]
    public void ParseOrigin_ReadsASongsAlbumAndMainArtist()
    {
        const string json = """
            { "data": [ { "id": "1499378115", "type": "songs",
              "attributes": { "name": "Alone Again", "artistName": "The Weeknd & Someone Else", "albumName": "After Hours",
                "url": "https://music.apple.com/us/album/alone-again/1499378108?i=1499378115" },
              "relationships": {
                "albums": { "data": [ { "id": "1499378108", "type": "albums", "attributes": {
                  "name": "After Hours", "artistName": "The Weeknd", "url": "https://music.apple.com/us/album/after-hours/1499378108",
                  "releaseDate": "2020-03-20", "trackCount": 14, "artwork": { "url": "https://a/{w}x{h}bb.jpg" } } } ] },
                "artists": { "data": [
                  { "id": "479756766", "type": "artists", "attributes": { "name": "The Weeknd" } },
                  { "id": "1", "type": "artists", "attributes": { "name": "Someone Else" } } ] } } } ] }
            """;

        var origin = AppleMusicApiParser.ParseOrigin(json);

        Assert.IsNotNull(origin);
        Assert.AreEqual(
            new CatalogAlbum("1499378108", "After Hours", "The Weeknd", "https://music.apple.com/us/album/after-hours/1499378108",
                "https://a/600x600bb.jpg", 2020, 14),
            origin.Album);
        Assert.AreEqual(new StreamingArtistRef(StreamingProvider.AppleMusic, "479756766", "The Weeknd"), origin.Artist);
    }

    [TestMethod]
    public void ParseOrigin_ReadsTheAlbumFromTheSongWhenTheAlbumIsListedWithoutDetails()
    {
        const string json = """
            { "data": [ { "id": "1499378115", "type": "songs",
              "attributes": { "name": "Alone Again", "artistName": "The Weeknd", "albumName": "After Hours",
                "releaseDate": "2020-03-20", "artwork": { "url": "https://a/{w}x{h}bb.jpg" },
                "url": "https://music.apple.com/gb/album/alone-again/1499378108?i=1499378115" },
              "relationships": {
                "albums": { "data": [ { "id": "1499378108", "type": "albums" } ] },
                "artists": { "data": [ { "id": "479756766", "type": "artists" } ] } } } ] }
            """;

        var origin = AppleMusicApiParser.ParseOrigin(json);

        Assert.IsNotNull(origin);
        Assert.AreEqual(
            new CatalogAlbum("1499378108", "After Hours", "The Weeknd", "https://music.apple.com/gb/album/alone-again/1499378108",
                "https://a/600x600bb.jpg", 2020, 0),
            origin.Album);
        Assert.AreEqual(new StreamingArtistRef(StreamingProvider.AppleMusic, "479756766", "The Weeknd"), origin.Artist);
    }

    [TestMethod]
    public void ParseOrigin_ReadsAnAlbumItselfAndItsArtist()
    {
        const string json = """
            { "data": [ { "id": "10", "type": "albums",
              "attributes": { "name": "Rumours", "artistName": "Fleetwood Mac", "url": "https://music.apple.com/us/album/rumours/10",
                "releaseDate": "1977-02-04", "trackCount": 11 },
              "relationships": { "artists": { "data": [ { "id": "158038", "type": "artists", "attributes": { "name": "Fleetwood Mac" } } ] } } } ] }
            """;

        var origin = AppleMusicApiParser.ParseOrigin(json);

        Assert.IsNotNull(origin);
        Assert.AreEqual("10", origin.Album?.Id);
        Assert.AreEqual("Rumours", origin.Album?.Title);
        Assert.AreEqual(1977u, origin.Album?.Year);
        Assert.AreEqual(new StreamingArtistRef(StreamingProvider.AppleMusic, "158038", "Fleetwood Mac"), origin.Artist);
    }

    [TestMethod]
    public void ParseOrigin_GivesOnlyWhatTheResponseNames()
    {
        // A song linked by its own page (not through its album) and listed with no artist id has neither.
        const string json = """
            { "data": [ { "id": "1499378115", "type": "songs", "attributes": { "name": "Alone Again", "artistName": "The Weeknd",
              "albumName": "After Hours", "url": "https://music.apple.com/us/song/alone-again/1499378115" } } ] }
            """;

        Assert.IsNull(AppleMusicApiParser.ParseOrigin(json));
        Assert.IsNull(AppleMusicApiParser.ParseOrigin("{}"));
        Assert.IsNull(AppleMusicApiParser.ParseOrigin("not json"));
    }

    private const string VideoResources = """
        { "id": "1445864491", "type": "music-videos", "attributes": {
            "name": "Bad Guy", "artistName": "Billie Eilish", "durationInMillis": 205000, "releaseDate": "2019-03-29",
            "url": "https://music.apple.com/gb/music-video/bad-guy/1445864491",
            "artwork": { "url": "https://is1-ssl.mzstatic.com/image/{w}x{h}mv.jpg" },
            "previews": [ { "url": "https://video.example/preview.m4v" } ] } },
        { "id": "1450695739", "type": "songs", "attributes": { "name": "Bad Guy", "artistName": "Billie Eilish" } },
        { "id": "2", "type": "music-videos", "attributes": { "name": "" } },
        { "id": "i.abc", "type": "music-videos", "attributes": { "name": "Uploaded" } },
        { "id": "1450000000", "type": "music-videos", "attributes": { "name": "Bury a Friend", "artistName": "Billie Eilish" } }
        """;

    [TestMethod]
    public void ParseMusicVideos_ReadsTitleArtistArtworkDurationAndLink()
    {
        var videos = AppleMusicApiParser.ParseMusicVideos($$"""{ "data": [ {{VideoResources}} ] }""", "gb");

        var video = videos[0];
        Assert.AreEqual(StreamingItemKind.MusicVideo, video.Kind);
        Assert.AreEqual(StreamingProvider.AppleMusic, video.Provider);
        Assert.AreEqual("1445864491", video.Id);
        Assert.AreEqual("Bad Guy", video.Title);
        Assert.AreEqual("Billie Eilish", video.Subtitle);
        Assert.AreEqual(System.TimeSpan.FromSeconds(205), video.Duration);
        Assert.AreEqual(2019u, video.Year);
        Assert.AreEqual("https://music.apple.com/gb/music-video/bad-guy/1445864491", video.ExternalUrl);
        Assert.AreEqual("https://video.example/preview.m4v", video.PreviewUrl);
        // The picture is asked for as a 16:9 frame, not a square cover.
        Assert.AreEqual("https://is1-ssl.mzstatic.com/image/640x360mv.jpg", video.ArtworkUrl);
    }

    [TestMethod]
    public void ParseMusicVideos_SkipsSongsAndVideosWithoutANameOrCatalogId()
    {
        var videos = AppleMusicApiParser.ParseMusicVideos($$"""{ "data": [ {{VideoResources}} ] }""", "gb");

        CollectionAssert.AreEqual(new[] { "1445864491", "1450000000" }, videos.Select(video => video.Id).ToArray());
        // A video listed without its own link gets one in the storefront asked.
        Assert.AreEqual("https://music.apple.com/gb/music-video/1450000000", videos[1].ExternalUrl);
        Assert.IsNull(videos[1].PreviewUrl);
    }

    [TestMethod]
    public void ParseMusicVideos_MalformedJsonGivesNone()
    {
        Assert.AreEqual(0, AppleMusicApiParser.ParseMusicVideos("{ not json", "us").Count);
        Assert.AreEqual(0, AppleMusicApiParser.ParseMusicVideos("{}", "us").Count);
    }

    [TestMethod]
    public void ParseCatalogAlbum_ReadsRelatedVideosAndFirstArtist()
    {
        var json = $$"""
            { "data": [ { "id": "1450695723", "type": "albums", "attributes": { "name": "WHEN WE ALL FALL ASLEEP, WHERE DO WE GO?" },
              "relationships": { "artists": { "data": [ { "id": "1065981054", "type": "artists" } ] } },
              "views": { "related-videos": { "data": [ {{VideoResources}} ] } } } ] }
            """;

        var album = AppleMusicApiParser.ParseCatalogAlbum(json, "gb");

        Assert.IsNotNull(album);
        Assert.AreEqual("1065981054", album.ArtistId);
        Assert.AreEqual(2, album.Videos.Count);
        Assert.AreEqual("Bad Guy", album.Videos[0].Title);
    }

    [TestMethod]
    public void ParseCatalogAlbum_WithoutTheViewOrArtistGivesNeither()
    {
        var album = AppleMusicApiParser.ParseCatalogAlbum("""{ "data": [ { "id": "10", "type": "albums", "attributes": { "name": "Rumours" } } ] }""", "us");

        Assert.IsNotNull(album);
        Assert.IsNull(album.ArtistId);
        Assert.AreEqual(0, album.Videos.Count);
        Assert.IsNull(AppleMusicApiParser.ParseCatalogAlbum("""{ "data": [] }""", "us"));
        Assert.IsNull(AppleMusicApiParser.ParseCatalogAlbum("not json", "us"));
    }

    private const string AlbumSearch = """
        { "results": { "albums": { "data": [
          { "id": "100", "type": "albums", "attributes": { "name": "Rumours", "artistName": "Tribute Band" } },
          { "id": "200", "type": "albums", "attributes": { "name": "Rumours (Deluxe Edition)", "artistName": "Fleetwood Mac" } },
          { "id": "300", "type": "albums", "attributes": { "name": "Rumours", "artistName": "Fleetwood Mac" } },
          { "id": "l.abc", "type": "library-albums", "attributes": { "name": "Tusk", "artistName": "Fleetwood Mac" } }
        ] } } }
        """;

    [TestMethod]
    public void ParseAlbumSearch_PrefersTheExactTitleThenAnotherEdition()
    {
        Assert.AreEqual("300", AppleMusicApiParser.ParseAlbumSearch(AlbumSearch, "rumours", "Fleetwood Mac"));
        Assert.AreEqual("200", AppleMusicApiParser.ParseAlbumSearch(AlbumSearch, "Rumours (Super Deluxe)", "Fleetwood Mac"));
    }

    [TestMethod]
    public void ParseAlbumSearch_NeedsTheArtistAndACatalogId()
    {
        Assert.IsNull(AppleMusicApiParser.ParseAlbumSearch(AlbumSearch, "Rumours", "Someone Else"));
        Assert.IsNull(AppleMusicApiParser.ParseAlbumSearch(AlbumSearch, "Tusk", "Fleetwood Mac"));
        Assert.IsNull(AppleMusicApiParser.ParseAlbumSearch("not json", "Rumours", "Fleetwood Mac"));
    }
}
