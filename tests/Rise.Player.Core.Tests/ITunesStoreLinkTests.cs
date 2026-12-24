using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public class ITunesStoreLinkTests
{
    [TestMethod]
    [DataRow("applemusic://song/1122782283", "1122782283", null)]
    [DataRow("applemusic://song/i.abc123", "i.abc123", null)]
    [DataRow("https://music.apple.com/gb/album/yellow/1122782080?i=1122782283", "1122782283", "gb")]
    [DataRow("https://music.apple.com/library/song/i.abc123", "i.abc123", null)]
    public void TryGetSong_ReadsAppleMusicSongs(string path, string id, string? storefront)
    {
        Assert.IsTrue(ITunesStoreLink.TryGetSong(path, out var songId, out var found));
        Assert.AreEqual(id, songId);
        Assert.AreEqual(storefront, found);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow(@"C:\Music\Yellow.mp3")]
    [DataRow("applemusic://station/ra.123")]
    [DataRow("https://music.apple.com/gb/album/parachutes/1122782080")]
    [DataRow("https://open.spotify.com/track/3AJwUDP919kvQ9QcozQPxg")]
    public void TryGetSong_IgnoresEverythingElse(string? path) =>
        Assert.IsFalse(ITunesStoreLink.TryGetSong(path, out _, out _));
}
