using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class AlbumEditionsTests
{
    [TestMethod]
    [DataRow("Midnights", "midnights")]
    [DataRow("Midnights (3am Edition)", "midnights")]
    [DataRow("Midnights (The Til Dawn Edition)", "midnights")]
    [DataRow("Abbey Road (Remastered 2019)", "abbey road")]
    [DataRow("Rumours - Deluxe Edition", "rumours")]
    [DataRow("1989 [Taylor's Version] [Deluxe]", "1989")]
    [DataRow("Greatest Hits, Vol. 2", "greatest hits, vol. 2")]
    [DataRow("Live at Wembley (Live)", "live at wembley (live)")]
    public void BaseTitle_DropsOnlyTheEdition(string title, string expected)
    {
        Assert.AreEqual(expected, AlbumEditions.BaseTitle(title));
    }

    [TestMethod]
    public void PreferFullestEditions_KeepsTheDeluxeEditionInTheFirstEditionsPlace()
    {
        var albums = new[]
        {
            Album("1", "Rumours", 11),
            Album("2", "Tusk", 20),
            Album("3", "Rumours (Deluxe Edition)", 36),
        };

        var preferred = AlbumEditions.PreferFullestEditions(albums);

        Assert.AreEqual(2, preferred.Count);
        Assert.AreEqual("3", preferred[0].Id);
        Assert.AreEqual("2", preferred[1].Id);
    }

    [TestMethod]
    public void PreferFullestEditions_PrefersExplicitOverCleanAndLeavesOutSingles()
    {
        var albums = new[]
        {
            Album("1", "Album", 12) with { IsClean = true },
            Album("2", "Album", 12),
            Album("3", "Hit - Single", 1) with { IsSingle = true },
        };

        var preferred = AlbumEditions.PreferFullestEditions(albums);

        Assert.AreEqual(1, preferred.Count);
        Assert.AreEqual("2", preferred[0].Id);
    }

    [TestMethod]
    public void AreSameAlbum_MatchesEditionsOfOneAlbum()
    {
        Assert.IsTrue(AlbumEditions.AreSameAlbum("Midnights", "Midnights (3am Edition)"));
        Assert.IsFalse(AlbumEditions.AreSameAlbum("Midnights", "Lover"));
    }

    private static CatalogAlbum Album(string id, string title, int tracks) =>
        new(id, title, "Artist", $"https://music.apple.com/us/album/{id}", null, 2020, tracks);
}
