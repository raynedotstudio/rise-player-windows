using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class StreamingItemRefTests
{
    [TestMethod]
    [DataRow("applemusic://song/1499378115", StreamingProvider.AppleMusic, StreamingRefKind.Song, "1499378115", null)]
    [DataRow("applemusic://song/i.AbC123", StreamingProvider.AppleMusic, StreamingRefKind.Song, "i.AbC123", null)]
    [DataRow("spotify:track:4cOdK2wGLETKBW3PvgPWqT", StreamingProvider.Spotify, StreamingRefKind.Song, "4cOdK2wGLETKBW3PvgPWqT", null)]
    [DataRow("https://music.apple.com/gb/song/alone-again/1499378115", StreamingProvider.AppleMusic, StreamingRefKind.Song, "1499378115", "gb")]
    [DataRow("https://music.apple.com/us/album/after-hours/1499378108?i=1499378115", StreamingProvider.AppleMusic, StreamingRefKind.Song, "1499378115", "us")]
    [DataRow("https://music.apple.com/us/album/after-hours/1499378108", StreamingProvider.AppleMusic, StreamingRefKind.Album, "1499378108", "us")]
    [DataRow("https://music.apple.com/de/artist/the-weeknd/479756766", StreamingProvider.AppleMusic, StreamingRefKind.Artist, "479756766", "de")]
    [DataRow("https://music.apple.com/library/song/i.AbC123", StreamingProvider.AppleMusic, StreamingRefKind.Song, "i.AbC123", null)]
    [DataRow("https://music.apple.com/library/albums/l.XyZ789", StreamingProvider.AppleMusic, StreamingRefKind.Album, "l.XyZ789", null)]
    [DataRow("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT", StreamingProvider.Spotify, StreamingRefKind.Song, "4cOdK2wGLETKBW3PvgPWqT", null)]
    [DataRow("https://open.spotify.com/intl-de/album/6eUW0wxWtzkFdaEFsTJto6?si=abc", StreamingProvider.Spotify, StreamingRefKind.Album, "6eUW0wxWtzkFdaEFsTJto6", null)]
    [DataRow("https://open.spotify.com/artist/0gxyHStUsqpMadRV0Di1Qt", StreamingProvider.Spotify, StreamingRefKind.Artist, "0gxyHStUsqpMadRV0Di1Qt", null)]
    public void TryParse_ReadsQueuePathsAndServiceLinks(string path, StreamingProvider provider, StreamingRefKind kind, string id, string? storefront)
    {
        Assert.IsTrue(StreamingItemRef.TryParse(path, out var reference));
        Assert.AreEqual(new StreamingItemRef(provider, kind, id, storefront), reference);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(@"C:\Music\Rumours\01 Second Hand News.flac")]
    [DataRow("applemusic://station/ra.985484166")]
    [DataRow("https://music.apple.com/us/station/chill/ra.985484166")]
    [DataRow("https://music.apple.com/us/playlist/todays-hits/pl.f4d106fed2bd41149aaacabb233eb5eb")]
    [DataRow("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M")]
    [DataRow("https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [DataRow("cdda://1")]
    public void TryParse_RejectsEverythingElse(string path)
    {
        Assert.IsFalse(StreamingItemRef.TryParse(path, out var reference));
        Assert.IsNull(reference);
    }

    [TestMethod]
    public void TryParse_RejectsAMissingPath()
    {
        Assert.IsFalse(StreamingItemRef.TryParse(null, out _));
    }

    [TestMethod]
    public void QueuePath_IsTheSongsOwnPathWhateverFormNamedIt()
    {
        Assert.IsTrue(StreamingItemRef.TryParse("https://music.apple.com/us/album/after-hours/1499378108?i=1499378115", out var apple));
        Assert.AreEqual("applemusic://song/1499378115", apple.QueuePath);

        Assert.IsTrue(StreamingItemRef.TryParse("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT", out var spotify));
        Assert.AreEqual("spotify:track:4cOdK2wGLETKBW3PvgPWqT", spotify.QueuePath);
    }

    [TestMethod]
    public void QueuePath_IsNullForAlbumsAndArtists()
    {
        Assert.IsNull(new StreamingItemRef(StreamingProvider.Spotify, StreamingRefKind.Album, "6eUW0wxWtzkFdaEFsTJto6").QueuePath);
        Assert.IsNull(new StreamingItemRef(StreamingProvider.AppleMusic, StreamingRefKind.Artist, "479756766", "us").QueuePath);
    }

    [TestMethod]
    public void IsLibraryId_IsTrueOnlyForAppleMusicLibraryItems()
    {
        Assert.IsTrue(new StreamingItemRef(StreamingProvider.AppleMusic, StreamingRefKind.Song, "i.AbC123").IsLibraryId);
        Assert.IsTrue(new StreamingItemRef(StreamingProvider.AppleMusic, StreamingRefKind.Album, "l.XyZ789").IsLibraryId);
        Assert.IsFalse(new StreamingItemRef(StreamingProvider.AppleMusic, StreamingRefKind.Song, "1499378115").IsLibraryId);
        Assert.IsFalse(new StreamingItemRef(StreamingProvider.Spotify, StreamingRefKind.Song, "4cOdK2wGLETKBW3PvgPWqT").IsLibraryId);
    }

    [TestMethod]
    public void CacheKey_TellsServicesAndKindsApart()
    {
        var song = new StreamingItemRef(StreamingProvider.AppleMusic, StreamingRefKind.Song, "1499378115", "us");
        var sameSongElsewhere = song with { Storefront = "gb" };
        var album = song with { Kind = StreamingRefKind.Album };

        Assert.AreEqual("AppleMusic:Song:1499378115", song.CacheKey);
        Assert.AreEqual(song.CacheKey, sameSongElsewhere.CacheKey);
        Assert.AreNotEqual(song.CacheKey, album.CacheKey);
    }
}
