using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AppleMusicAlbumQueryTests
{
    private const string LocalSong = @"C:\Music\Rumours\01 Second Hand News.flac";

    [TestMethod]
    public void For_AnAlbumOpenedFromAppleMusicIsAskedForByItsLink()
    {
        var query = AppleMusicAlbumQuery.For("Rumours", "Fleetwood Mac", new[] { "https://music.apple.com/gb/album/rumours/594061854" });

        Assert.IsNotNull(query);
        Assert.AreEqual(new AppleMusicLink(AppleMusicLinkKind.Album, "594061854", "gb"), query.Album);
        Assert.IsNull(query.Song);
        Assert.AreEqual("album:594061854", query.CacheKey);
    }

    [TestMethod]
    public void For_ALibraryAlbumLinkIsKnownAsOne()
    {
        var query = AppleMusicAlbumQuery.For("Rumours", "Fleetwood Mac", new[] { "https://music.apple.com/library/albums/l.XyZ789" });

        Assert.IsNotNull(query);
        Assert.IsTrue(query.Album is { Id: "l.XyZ789", IsLibrary: true });
        Assert.AreEqual("album:l.XyZ789", query.CacheKey);
    }

    [TestMethod]
    [DataRow("https://music.apple.com/us/album/rumours/594061854?i=594061860", "594061860")]
    [DataRow("applemusic://song/594061860", "594061860")]
    [DataRow("applemusic://song/i.AbC123", "i.AbC123")]
    public void For_AnAppleMusicSongStandsForItsAlbum(string path, string songId)
    {
        var query = AppleMusicAlbumQuery.For("Rumours", "Fleetwood Mac", new[] { path });

        Assert.IsNotNull(query);
        Assert.IsNull(query.Album);
        Assert.AreEqual(songId, query.Song?.Id);
        Assert.AreEqual($"song:{songId}", query.CacheKey);
    }

    [TestMethod]
    public void For_AFusedAlbumIsAskedForByItsFirstAppleMusicSong()
    {
        var query = AppleMusicAlbumQuery.For("Rumours", "Fleetwood Mac", new[] { LocalSong, "applemusic://song/594061860", "applemusic://song/594061861" });

        Assert.AreEqual("594061860", query?.Song?.Id);
    }

    [TestMethod]
    public void For_AnAlbumOfFilesIsAskedForByNameInAnyEdition()
    {
        var query = AppleMusicAlbumQuery.For("Rumours (Deluxe Edition)", " Fleetwood Mac ", new[] { LocalSong });

        Assert.IsNotNull(query);
        Assert.IsNull(query.Album);
        Assert.IsNull(query.Song);
        Assert.AreEqual("Rumours (Deluxe Edition)", query.Title);
        Assert.AreEqual(AppleMusicAlbumQuery.For("Rumours", "Fleetwood Mac", Array.Empty<string>())?.CacheKey, query.CacheKey);
    }

    [TestMethod]
    [DataRow("spotify:track:4cOdK2wGLETKBW3PvgPWqT")]
    [DataRow("https://open.spotify.com/album/6eUW0wxWtzkFdaEFsTJto6")]
    public void For_ASpotifyAlbumHasNoQuery(string spotifyPath)
    {
        Assert.IsNull(AppleMusicAlbumQuery.For("Rumours", "Fleetwood Mac", new[] { spotifyPath }));
        Assert.IsNull(AppleMusicAlbumQuery.For("Rumours", "Fleetwood Mac", new[] { LocalSong, spotifyPath }));
    }
}
