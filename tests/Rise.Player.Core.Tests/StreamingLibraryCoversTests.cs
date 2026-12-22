using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class StreamingLibraryCoversTests
{
    private const string Lasting = "https://is1-ssl.mzstatic.com/image/thumb/a/600x600bb.jpg";
    private const string Expiring = "https://store-030.blobstore.apple.com/sq/a?X-Amz-Expires=86400&X-Amz-Signature=x";
    private static readonly Dictionary<string, string> Nothing = new();

    private static StreamingLibrarySong Song(string title, string album, string artist, string? cover) =>
        new("applemusic://song/" + title, title, album, artist, "", 0, 0, 0, 0, cover);

    private static StreamingHomeItem Album(string title, string artist, string? cover = Lasting) =>
        new("1", title, artist, cover, null, null, TimeSpan.Zero, 0, 0, StreamingItemKind.Album, StreamingProvider.AppleMusic);

    [TestMethod]
    [DataRow(Lasting, true)]
    [DataRow(Expiring, false)]
    [DataRow("file:///C:/covers/a.img", true)]
    [DataRow("", false)]
    [DataRow(null, false)]
    public void Lasts_IsFalseForSignedAndMissingCovers(string? url, bool lasts) =>
        Assert.AreEqual(lasts, StreamingLibraryCovers.Lasts(url));

    [TestMethod]
    public void Fill_TakesTheCoverOfAnotherSongOfTheAlbum()
    {
        var songs = StreamingLibraryCovers.Fill(
            [Song("a", "Record", "Main, Guest", null), Song("b", "record ", "Main", Lasting), Song("c", "Record", "Someone Else", Expiring), Song("d", "", "Main", null)],
            Nothing);

        CollectionAssert.AreEqual(new[] { Lasting, Lasting, Expiring, null }, songs.Select(song => song.ArtworkUrl).ToArray());
    }

    [TestMethod]
    public void Fill_ReusesCoversFoundBefore()
    {
        var known = StreamingLibraryCovers.CoversByAlbum([Song("a", "Record", "Main", "file:///C:/covers/a.img")]);

        var song = StreamingLibraryCovers.Fill([Song("a", "Record", "Main", Expiring)], known).Single();

        Assert.AreEqual("file:///C:/covers/a.img", song.ArtworkUrl);
    }

    [TestMethod]
    public void AlbumsWithoutCovers_ListsEachOncePreferringAWorkingLink()
    {
        var left = StreamingLibraryCovers.AlbumsWithoutCovers(
            [Song("a", "One", "Main", null), Song("b", "One", "Main", Expiring), Song("c", "Two", "Main", Lasting), Song("d", "Three", "Main", null)]);

        CollectionAssert.AreEqual(new[] { "b", "d" }, left.Select(song => song.Title).ToArray());
    }

    [TestMethod]
    public void CoverAmong_PrefersTheAlbumThenAnotherEditionByTheArtist()
    {
        var album = new StreamingAlbumKey("Midnights", "Taylor Swift");
        Assert.AreEqual(Lasting, StreamingLibraryCovers.CoverAmong([Album("Midnights (3am Edition)", "Taylor Swift", "https://x/other.jpg"), Album("Midnights", "Taylor Swift")], album));
        Assert.AreEqual("https://x/other.jpg", StreamingLibraryCovers.CoverAmong([Album("Midnights (3am Edition)", "Taylor Swift", "https://x/other.jpg")], album));
        Assert.IsNull(StreamingLibraryCovers.CoverAmong([Album("Midnights", "Lullaby Players")], album));
        Assert.IsNull(StreamingLibraryCovers.CoverAmong([Album("Greatest Hits", "Queen")], new StreamingAlbumKey("Greatest Hits", "")));
    }

    [TestMethod]
    public void AppleMusicSongs_PreferTheCatalogCoverToOneThatExpires()
    {
        var json = $$"""
            {"meta":{"total":3679},"data":[
              {"id":"i.A","attributes":{"name":"Signed","artwork":{"url":"{{Expiring}}"},"playParams":{"catalogId":"1"} },
               "relationships":{"catalog":{"data":[{"id":"1","attributes":{"artwork":{"url":"https://c/{w}x{h}bb.jpg"} } }]} } },
              {"id":"i.B","attributes":{"name":"Blank","artwork":{"url":""},"playParams":{"catalogId":"2"} },
               "relationships":{"catalog":{"data":[{"id":"2","attributes":{"artwork":{"url":"https://c/{w}x{h}bb.jpg"} } }]} } },
              {"id":"i.C","attributes":{"name":"Upload","artwork":{"url":"{{Expiring}}"} } }
            ]}
            """;

        var page = StreamingLibraryParser.ParseAppleMusicSongs(json);

        Assert.AreEqual(3679, page.Total);
        CollectionAssert.AreEqual(new[] { "https://c/600x600bb.jpg", "https://c/600x600bb.jpg", Expiring }, page.Songs.Select(song => song.ArtworkUrl).ToArray());
    }
}
