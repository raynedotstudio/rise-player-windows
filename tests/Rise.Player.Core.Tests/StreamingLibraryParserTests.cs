using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class StreamingLibraryParserTests
{
    [TestMethod]
    public void AppleMusicSongs_PlayByCatalogIdAndKeepLibraryDetails()
    {
        const string json = """
            {"next":"/v1/me/library/songs?offset=100","data":[
              {"id":"i.AAA","type":"library-songs","attributes":{
                "name":"Song One","albumName":"Album","artistName":"Artist","genreNames":["Pop","Music"],
                "releaseDate":"2021-05-01","trackNumber":3,"durationInMillis":200000,"dateAdded":"2024-01-02T03:04:05Z",
                "artwork":{"url":"https://img/{w}x{h}bb.jpg"},"playParams":{"id":"i.AAA","catalogId":"12345"}}},
              {"id":"i.BBB","type":"library-songs","attributes":{"name":"Upload","playParams":{"id":"i.BBB"}}},
              {"id":"i.CCC","type":"library-songs","attributes":{"playParams":{"id":"i.CCC"}}}
            ]}
            """;

        var page = StreamingLibraryParser.ParseAppleMusicSongs(json);

        Assert.IsTrue(page.HasMore);
        Assert.AreEqual(2, page.Songs.Count);
        var song = page.Songs[0];
        Assert.AreEqual("applemusic://song/12345", song.Path);
        Assert.AreEqual(("Song One", "Album", "Artist", "Pop"), (song.Title, song.Album, song.Artist, song.Genre));
        Assert.AreEqual((2021u, 3u, 200000L), (song.Year, song.TrackNumber, song.DurationMs));
        Assert.AreEqual(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero).ToUnixTimeMilliseconds(), song.AddedMs);
        Assert.AreEqual("https://img/600x600bb.jpg", song.ArtworkUrl);
        Assert.AreEqual("applemusic://song/i.BBB", page.Songs[1].Path);
    }

    [TestMethod]
    public void AppleMusicSongs_TakeMissingDetailsFromTheCatalogSong()
    {
        const string json = """
            {"data":[{"id":"i.V7B","type":"library-songs",
              "attributes":{"name":"Mardy Bum","albumName":"Whatever People Say I Am","artistName":"Arctic Monkeys","genreNames":[],
                "playParams":{"id":"i.V7B","kind":"song","isLibrary":true}},
              "relationships":{"catalog":{"data":[{"id":"1059128201","type":"songs",
                "attributes":{"releaseDate":"2006-01-23","genreNames":["Alternative","Music"],"artwork":{"url":"https://c/{w}x{h}bb.jpg"}}}]}}}]}
            """;

        var song = StreamingLibraryParser.ParseAppleMusicSongs(json).Songs.Single();

        Assert.AreEqual("applemusic://song/1059128201", song.Path);
        Assert.AreEqual(2006u, song.Year);
        Assert.AreEqual("Alternative", song.Genre);
        Assert.AreEqual("https://c/600x600bb.jpg", song.ArtworkUrl);
    }

    [TestMethod]
    public void AppleMusicSongs_LastPageHasNoMore() =>
        Assert.IsFalse(StreamingLibraryParser.ParseAppleMusicSongs("""{"data":[]}""").HasMore);

    [TestMethod]
    public void SpotifyLikedSongs_UseAlbumArtistAndReportMorePages()
    {
        const string json = """
            {"data":{"me":{"library":{"tracks":{"totalCount":3,"items":[
              {"addedAt":{"isoString":"2024-02-03T00:00:00Z"},"track":{"_uri":"spotify:track:4uLU6hMCjMI75M1A2tKUQC","data":{
                "name":"Liked","trackNumber":2,"duration":{"totalMilliseconds":180000},
                "artists":{"items":[{"profile":{"name":"Guest"}},{"profile":{"name":"Main"}}]},
                "albumOfTrack":{"name":"Record","date":{"isoString":"2019-01-01T00:00:00Z"},
                  "artists":{"items":[{"profile":{"name":"Main"}}]},
                  "coverArt":{"sources":[{"url":"https://small","width":64},{"url":"https://large","width":640}]}}}}},
              {"track":{"_uri":"spotify:episode:abc","data":{"name":"Not a song"}}}
            ]}}}}}
            """;

        var page = StreamingLibraryParser.ParseSpotifyLikedSongs(json, offset: 0);

        Assert.IsTrue(page.HasMore);
        var song = page.Songs.Single();
        Assert.AreEqual("spotify:track:4uLU6hMCjMI75M1A2tKUQC", song.Path);
        Assert.AreEqual(("Liked", "Record", "Main"), (song.Title, song.Album, song.Artist));
        Assert.AreEqual((2019u, 2u, 180000L), (song.Year, song.TrackNumber, song.DurationMs));
        Assert.AreEqual("https://large", song.ArtworkUrl);
        Assert.IsFalse(StreamingLibraryParser.ParseSpotifyLikedSongs(json, offset: 1).HasMore);
    }

    [TestMethod]
    public void SpotifyLikedSongs_UnexpectedShapeIsEmpty()
    {
        var page = StreamingLibraryParser.ParseSpotifyLikedSongs("""{"errors":[]}""", offset: 0);
        Assert.AreEqual(0, page.Songs.Count);
        Assert.IsFalse(page.HasMore);
    }
}
