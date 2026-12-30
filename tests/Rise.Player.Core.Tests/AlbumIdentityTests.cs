using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class AlbumIdentityTests
{
    [TestMethod]
    [DataRow("Rumours", "Fleetwood Mac", "Rumours", "Fleetwood Mac")]
    [DataRow("Rumours", "Fleetwood Mac", " rumours ", "FLEETWOOD MAC")]
    // A song credits everyone on it; its album credits the main artist.
    [DataRow("Starboy", "The Weeknd", "Starboy", "The Weeknd, Daft Punk")]
    [DataRow("Views", "Drake", "Views", "Drake feat. Rihanna")]
    // A library album takes its artist from one of its songs, which can be the longer credit.
    [DataRow("Views", "Drake ft. Rihanna", "Views", "Drake")]
    [DataRow("Watch the Throne", "JAY-Z & Kanye West", "Watch the Throne", "Kanye West; JAY-Z")]
    [DataRow("I Am", "Earth, Wind & Fire", "I Am", "Earth, Wind & Fire")]
    [DataRow("Back in Black", "AC/DC", "Back in Black", "AC/DC")]
    public void IsAlbum_MatchesTheTitleAndAnArtistInCommon(string albumTitle, string albumArtist, string title, string artist)
    {
        Assert.IsTrue(AlbumIdentity.IsAlbum(albumTitle, albumArtist, title, artist));
    }

    [TestMethod]
    // Two artists' albums of the same name.
    [DataRow("Greatest Hits", "Queen", "Greatest Hits", "ABBA")]
    // Part of a name is another artist.
    [DataRow("Greatest Hits", "Eagles", "Greatest Hits", "Eagles of Death Metal")]
    [DataRow("Greatest Hits", "Eagles of Death Metal", "Greatest Hits", "Eagles")]
    // An edition has other songs, so it is another album.
    [DataRow("Rumours (Deluxe Edition)", "Fleetwood Mac", "Rumours", "Fleetwood Mac")]
    [DataRow("Rumours", "Fleetwood Mac", "", "Fleetwood Mac")]
    [DataRow("Rumours", "Fleetwood Mac", "  ", "")]
    public void IsAlbum_RejectsAnotherAlbum(string albumTitle, string albumArtist, string title, string artist)
    {
        Assert.IsFalse(AlbumIdentity.IsAlbum(albumTitle, albumArtist, title, artist));
    }

    [TestMethod]
    [DataRow("Rumours", "", "Rumours", "Fleetwood Mac")]
    [DataRow("Rumours", "Fleetwood Mac", "Rumours", "")]
    [DataRow("Rumours", " ", "Rumours", "")]
    public void IsAlbum_GoesByTheTitleWhenEitherSideNamesNoArtist(string albumTitle, string albumArtist, string title, string artist)
    {
        Assert.IsTrue(AlbumIdentity.IsAlbum(albumTitle, albumArtist, title, artist));
    }

    [TestMethod]
    [DataRow("Daft Punk", "The Weeknd, Daft Punk", true)]
    [DataRow("daft punk", "The Weeknd featuring Daft Punk", true)]
    [DataRow("Simon & Garfunkel", "Paul Simon", false)]
    [DataRow("Eagles", "Eagles of Death Metal", false)]
    [DataRow("", "Eagles", false)]
    [DataRow(" , ", "&", false)]
    public void ShareAnArtist_ComparesWholeNames(string first, string second, bool expected)
    {
        Assert.AreEqual(expected, AlbumIdentity.ShareAnArtist(first, second));
    }

    [TestMethod]
    [DataRow("B'Day", "Beyoncé", @"C:\a\1.flac", "b'day ", "Beyoncé & Shakira", @"D:\b\2.flac", true)]
    [DataRow("Hits", "A", @"C:\hits\1.flac", "Hits", "B", @"C:\hits\2.flac", true)]
    [DataRow("Hits", "A", @"C:\a\1.flac", "Hits", "B", @"C:\b\1.flac", false)]
    [DataRow("", "A", @"C:\a\1.flac", "", "A", @"C:\a\2.flac", false)]
    [DataRow("Hits", "A", "applemusic:track:1", "Hits", "B", "applemusic:track:2", false)]
    public void RestOfAlbum_ComparesTitleThenArtistOrFolder(string album, string artist, string path, string otherAlbum, string otherArtist, string otherPath, bool expected) =>
        CollectionAssert.AreEqual(
            expected ? new[] { 1 } : [],
            QueueEdits.RestOfAlbum([new AlbumSong(0, path, album, artist), new AlbumSong(1, otherPath, otherAlbum, otherArtist)], current: 0));
}
