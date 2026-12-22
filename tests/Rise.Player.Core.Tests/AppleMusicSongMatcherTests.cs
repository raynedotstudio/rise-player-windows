using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AppleMusicSongMatcherTests
{
    private static MusicTrack Song(string id, string title, string artist, string album, int seconds) =>
        new(title, artist, album, null, null, TimeSpan.FromSeconds(seconds)) { AppleMusicId = id };

    private static readonly MusicTrack Wanted = Song("i.abc", "Ciao Adios", "Anne-Marie", "Speak Your Mind", 200);

    [TestMethod]
    public void FindSame_PrefersTheSameAlbum()
    {
        var found = AppleMusicSongMatcher.FindSame(Wanted, new[]
        {
            Song("1", "Ciao Adios", "Anne-Marie", "Hits 2017", 200),
            Song("2", "Ciao Adios", "Anne-Marie", "Speak Your Mind (Deluxe)", 201)
        });
        Assert.AreEqual("2", found);
    }

    [TestMethod]
    public void FindSame_TakesAnotherAlbumWhenItIsTheSameRecording() =>
        Assert.AreEqual("1", AppleMusicSongMatcher.FindSame(Wanted, new[] { Song("1", "Ciao Adios", "Anne-Marie", "Ciao Adios - Single", 200) }));

    [TestMethod]
    [DataRow("Ciao Adios (Live)", "Anne-Marie", 200, DisplayName = "Another version")]
    [DataRow("Ciao Adios", "Someone Else", 200, DisplayName = "Another artist")]
    [DataRow("Ciao Adios", "Anne-Marie", 260, DisplayName = "Another length")]
    public void FindSame_RefusesADifferentRecording(string title, string artist, int seconds) =>
        Assert.IsNull(AppleMusicSongMatcher.FindSame(Wanted, new[] { Song("1", title, artist, "Speak Your Mind", seconds) }));

    [TestMethod]
    public void FindSame_IgnoresGuestsWrittenInTheTitle() =>
        Assert.AreEqual("1", AppleMusicSongMatcher.FindSame(
            Song("i.x", "Rockabye", "Clean Bandit", "", 251),
            new[] { Song("1", "Rockabye (feat. Sean Paul & Anne-Marie)", "Clean Bandit", "Rockabye", 251) }));

    [TestMethod]
    public void FindSame_IgnoresLibraryIds() =>
        Assert.IsNull(AppleMusicSongMatcher.FindSame(Wanted, new[] { Wanted }));

    [TestMethod]
    public void ParseLibrarySong_TakesTheIncludedCatalogSong()
    {
        const string json = """
            {"data":[{"id":"i.abc","type":"library-songs",
              "attributes":{"name":"Song","artistName":"Artist","durationInMillis":1000,"playParams":{"id":"i.abc","kind":"song","isLibrary":true}},
              "relationships":{"catalog":{"data":[{"id":"123","type":"songs"}]}}}]}
            """;
        Assert.AreEqual("123", AppleMusicSongMatcher.ParseLibrarySong(json)?.AppleMusicId);
    }

    [TestMethod]
    public void ParseLibrarySong_KeepsTheLibraryIdWithoutACatalogSong()
    {
        const string json = """
            {"data":[{"id":"i.abc","type":"library-songs","attributes":{"name":"Song","artistName":"Artist","playParams":{"id":"i.abc","kind":"song"}},
              "relationships":{"catalog":{"data":[]}}}]}
            """;
        Assert.AreEqual("i.abc", AppleMusicSongMatcher.ParseLibrarySong(json)?.AppleMusicId);
    }

    [TestMethod]
    public void ParseSongSearch_ReadsTheSongs()
    {
        const string json = """
            {"results":{"songs":{"data":[{"id":"5","type":"songs","attributes":{"name":"Song","artistName":"Artist","playParams":{"id":"5","kind":"song"}}}]}}}
            """;
        Assert.AreEqual("5", AppleMusicSongMatcher.ParseSongSearch(json)[0].AppleMusicId);
        Assert.AreEqual(0, AppleMusicSongMatcher.ParseSongSearch("not json").Count);
    }
}
