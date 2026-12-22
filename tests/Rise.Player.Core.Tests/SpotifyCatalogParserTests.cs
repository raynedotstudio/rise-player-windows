using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class SpotifyCatalogParserTests
{
    [TestMethod]
    public void ParseTrackOrigin_ReadsTheAlbumAndFirstArtist()
    {
        const string json = """
            { "data": { "trackUnion": {
              "__typename": "Track",
              "uri": "spotify:track:4cOdK2wGLETKBW3PvgPWqT",
              "name": "Never Gonna Give You Up",
              "albumOfTrack": {
                "uri": "spotify:album:6eUW0wxWtzkFdaEFsTJto6",
                "name": "Whenever You Need Somebody",
                "coverArt": { "sources": [
                  { "url": "https://i.scdn.co/image/small", "width": 64 },
                  { "url": "https://i.scdn.co/image/large", "width": 640 } ] },
                "date": { "isoString": "1987-11-12T00:00:00Z" },
                "tracks": { "totalCount": 10, "items": [ { "track": { "uri": "spotify:track:4cOdK2wGLETKBW3PvgPWqT" } } ] }
              },
              "firstArtist": { "items": [
                { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": "Rick Astley" } } ] },
              "otherArtists": { "items": [
                { "uri": "spotify:artist:1dfeR4HaWDbWqFHLkxsg1d", "profile": { "name": "Someone Else" } } ] }
            } } }
            """;

        var origin = SpotifyCatalogParser.ParseTrackOrigin(json);

        Assert.IsNotNull(origin);
        Assert.AreEqual(
            new CatalogAlbum("6eUW0wxWtzkFdaEFsTJto6", "Whenever You Need Somebody", "Rick Astley",
                "https://open.spotify.com/album/6eUW0wxWtzkFdaEFsTJto6", "https://i.scdn.co/image/large", 1987, 10),
            origin.Album);
        Assert.AreEqual(new StreamingArtistRef(StreamingProvider.Spotify, "0gxyHStUsqpMadRV0Di1Qt", "Rick Astley"), origin.Artist);
    }

    [TestMethod]
    public void ParseTrackOrigin_FallsBackToTheTracksOrAlbumsArtistList()
    {
        const string fromArtists = """
            { "data": { "trackUnion": { "artists": { "items": [
              { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": "Rick Astley" } } ] } } } }
            """;
        const string fromAlbum = """
            { "data": { "trackUnion": { "albumOfTrack": {
              "uri": "spotify:album:6eUW0wxWtzkFdaEFsTJto6", "name": "Whenever You Need Somebody",
              "artists": { "items": [ { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": "Rick Astley" } } ] } } } } }
            """;

        var withoutAlbum = SpotifyCatalogParser.ParseTrackOrigin(fromArtists);
        var withAlbum = SpotifyCatalogParser.ParseTrackOrigin(fromAlbum);

        Assert.IsNull(withoutAlbum?.Album);
        Assert.AreEqual("0gxyHStUsqpMadRV0Di1Qt", withoutAlbum?.Artist?.Id);
        Assert.AreEqual("Rick Astley", withAlbum?.Artist?.Name);
        Assert.AreEqual("Rick Astley", withAlbum?.Album?.Artist);
        Assert.AreEqual(0u, withAlbum?.Album?.Year);
        Assert.IsNull(withAlbum?.Album?.ArtworkUrl);
    }

    [TestMethod]
    public void ParseAlbumOrigin_ReadsTheAlbumItselfAndItsFirstArtist()
    {
        const string json = """
            { "data": { "albumUnion": {
              "uri": "spotify:album:6eUW0wxWtzkFdaEFsTJto6",
              "name": "Whenever You Need Somebody",
              "coverArt": { "sources": [ { "url": "https://i.scdn.co/image/large", "width": 640 } ] },
              "date": { "isoString": "1987-11-12T00:00:00Z" },
              "tracksV2": { "totalCount": 10, "items": [] },
              "artists": { "items": [
                { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": "Rick Astley" } },
                { "uri": "spotify:artist:1dfeR4HaWDbWqFHLkxsg1d", "profile": { "name": "Someone Else" } } ] }
            } } }
            """;

        var origin = SpotifyCatalogParser.ParseAlbumOrigin(json);

        Assert.IsNotNull(origin);
        Assert.AreEqual("6eUW0wxWtzkFdaEFsTJto6", origin.Album?.Id);
        Assert.AreEqual("Whenever You Need Somebody", origin.Album?.Title);
        Assert.AreEqual("Rick Astley", origin.Album?.Artist);
        Assert.AreEqual(1987u, origin.Album?.Year);
        Assert.AreEqual(10, origin.Album?.TrackCount);
        Assert.AreEqual(new StreamingArtistRef(StreamingProvider.Spotify, "0gxyHStUsqpMadRV0Di1Qt", "Rick Astley"), origin.Artist);
    }

    [TestMethod]
    public void ParseOrigin_SkipsAnAlbumOrArtistWithoutAUsableIdOrName()
    {
        const string json = """
            { "data": { "trackUnion": {
              "albumOfTrack": { "uri": "spotify:album:short", "name": "Whenever You Need Somebody" },
              "firstArtist": { "items": [ { "uri": "spotify:artist:0gxyHStUsqpMadRV0Di1Qt", "profile": { "name": " " } } ] }
            } } }
            """;

        Assert.IsNull(SpotifyCatalogParser.ParseTrackOrigin(json));
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("not json")]
    [DataRow("""{ "errors": [ { "message": "PersistedQueryNotFound" } ] }""")]
    [DataRow("""{ "data": { "trackUnion": { "__typename": "NotFound" }, "albumUnion": { "__typename": "NotFound" } } }""")]
    public void ParseOrigin_IsNullWhenTheResponseNamesNothing(string json)
    {
        Assert.IsNull(SpotifyCatalogParser.ParseTrackOrigin(json));
        Assert.IsNull(SpotifyCatalogParser.ParseAlbumOrigin(json));
    }
}
