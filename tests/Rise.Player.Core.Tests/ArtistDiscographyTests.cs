using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class ArtistDiscographyTests
{
    private static StreamingHomeItem Release(string title, uint year, int tracks = 10) => new(
        title + year, title, "Band", null, "https://music.apple.com/us/album/1", null, TimeSpan.Zero, tracks, year, StreamingItemKind.Album, StreamingProvider.AppleMusic);

    private static StreamingHomeItem Song(string id, string title) => new(
        id, title, "Band", null, null, null, TimeSpan.Zero, 1, 0, StreamingItemKind.Track, StreamingProvider.AppleMusic);

    private static T[] List<T>(params T[] items) => items;

    [TestMethod]
    public void Place_ShowsTheLibrarysAlbumInPlaceOfTheServices_NewestFirst()
    {
        var discography = new ArtistDiscography(List(new OwnedAlbum("first", 1999, 10, OnDevice: true), new OwnedAlbum("Bootleg", 0, 3, OnDevice: true)));

        var albums = discography.PlaceWithRest(List(Release("First", 1998), Release("Second", 2005)));

        CollectionAssert.AreEqual(new[] { "Second", null, null }, albums.Select(a => a.Release?.Title).ToArray());
        CollectionAssert.AreEqual(new int?[] { null, 0, 1 }, albums.Select(a => a.Owned).ToArray());
    }

    [TestMethod]
    public void Place_KeepsTheServicesReleaseWhenOnlyPartOfItIsSaved()
    {
        var saved = new ArtistDiscography(List(new OwnedAlbum("First", 1998, 1, OnDevice: false)));
        var files = new ArtistDiscography(List(new OwnedAlbum("First", 1998, 1, OnDevice: true)));

        Assert.AreEqual("First", saved.PlaceWithRest(List(Release("First", 1998))).Single().Release?.Title);
        Assert.AreEqual(0, files.PlaceWithRest(List(Release("First", 1998))).Single().Owned);
    }

    [TestMethod]
    public void Place_TellsAlbumsOfOneTitleApartByYear()
    {
        var discography = new ArtistDiscography(List(new OwnedAlbum("Band", 1980, 10, OnDevice: true)));

        var albums = discography.PlaceWithRest(List(Release("Band", 1977), Release("Band", 1980), Release("Band", 1980)));

        CollectionAssert.AreEqual(new int?[] { 0, null }, albums.Select(a => a.Owned).ToArray());
    }

    [TestMethod]
    public void Place_PutsAnAlbumInTheFirstSectionOnly()
    {
        var discography = new ArtistDiscography(List(new OwnedAlbum("One - Single", 2020, 1, OnDevice: true)));

        Assert.AreEqual(0, discography.Place(List(Release("One - Single", 2020, 1))).Single().Owned);
        Assert.AreEqual(0, discography.PlaceWithRest(List<StreamingHomeItem>()).Count);
    }

    [TestMethod]
    public void MergeSongs_UsesTheLibrarysCopyAndKeepsWhatTheServiceLacks()
    {
        OwnedSong[] owned =
        [
            new(@"C:\Music\b.flac", "B-Side!", "First", 1998),
            new("applemusic://song/3", "C (Saved)", "First", 1998),
            new(@"C:\Music\hidden.flac", "Hidden", "First", 1998),
            new(@"C:\Music\demo.mp3", "Demo", "Tapes", 2010),
        ];

        var groups = ArtistDiscography.MergeSongs(owned, List(new StreamingAlbumSongs(Release("First", 1998), List(Song("1", "A"), Song("2", "B Side"), Song("3", "C")))));

        CollectionAssert.AreEqual(new[] { "Tapes", "First" }, groups.Select(g => g.Album).ToArray());
        CollectionAssert.AreEqual(new int?[] { null, 0, 1, 2 }, groups[1].Songs.Select(s => s.Owned).ToArray());
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 0 }, groups[1].Songs.Select(s => s.TrackNumber).ToArray());
        Assert.AreEqual("A", groups[1].Songs[0].Song?.Title);
    }
}
