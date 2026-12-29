using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class SpotifyLinkParserTests
{
    [TestMethod]
    [DataRow("https://open.spotify.com/track/4cOdK2wGLETKBW3PvgPWqT", SpotifyLinkKind.Track, "4cOdK2wGLETKBW3PvgPWqT")]
    [DataRow("https://open.spotify.com/intl-de/album/6eUW0wxWtzkFdaEFsTJto6?si=abc", SpotifyLinkKind.Album, "6eUW0wxWtzkFdaEFsTJto6")]
    [DataRow("https://open.spotify.com/embed/playlist/37i9dQZF1DXcBWIGoYBM5M", SpotifyLinkKind.Playlist, "37i9dQZF1DXcBWIGoYBM5M")]
    [DataRow("https://open.spotify.com/artist/0gxyHStUsqpMadRV0Di1Qt", SpotifyLinkKind.Artist, "0gxyHStUsqpMadRV0Di1Qt")]
    [DataRow("https://open.spotify.com/show/0gxyHStUsqpMadRV0Di1Qt", SpotifyLinkKind.Show, "0gxyHStUsqpMadRV0Di1Qt")]
    [DataRow("https://open.spotify.com/episode/0gxyHStUsqpMadRV0Di1Qt?si=abc", SpotifyLinkKind.Episode, "0gxyHStUsqpMadRV0Di1Qt")]
    public void TryParseUrl_ReadsKindAndId(string url, SpotifyLinkKind kind, string id)
    {
        Assert.IsTrue(SpotifyLinkParser.TryParseUrl(url, out var link));
        Assert.AreEqual(kind, link.Kind);
        Assert.AreEqual(id, link.Id);
    }

    [TestMethod]
    [DataRow("https://open.spotify.com.evil.example/track/abc")]
    [DataRow("https://music.apple.com/us/album/x/1")]
    [DataRow("https://open.spotify.com/concert/abc")]
    [DataRow("not a url")]
    public void TryParseUrl_RejectsUnsupportedLinks(string url)
    {
        Assert.IsFalse(SpotifyLinkParser.TryParseUrl(url, out _));
    }
}
