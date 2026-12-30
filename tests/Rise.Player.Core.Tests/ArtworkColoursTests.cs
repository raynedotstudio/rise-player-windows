using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class ArtworkColoursTests
{
    // One pixel of 0xE61E1E.
    private static readonly byte[] RedPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGN4JicHAAMQASNXtbz+AAAAAElFTkSuQmCC");

    [TestMethod]
    public void PicturesGiveTheirColours()
    {
        Assert.AreEqual(0xE61E1E, ArtworkColours.OfPlaying(RedPng));
        Assert.IsNull(ArtworkColours.OfPlaying([1, 2, 3]));
    }

    [TestMethod]
    public void ColoursFollowTheTheme()
    {
        Assert.AreEqual(new PageColours(0xE0D6D1, 0x000000), ArtworkColours.ForPage(0x643219, lightTheme: true));
        Assert.AreEqual(new PageColours(0x28140A, 0xFFFFFF), ArtworkColours.ForPage(0x643219, lightTheme: false));
        Assert.AreEqual(0xF0F0F0, ArtworkColours.BarTint(null, lightTheme: true));
        Assert.IsTrue(ArtworkColours.IsLight(ArtworkColours.BarTint(0xE81123, lightTheme: true)));
        Assert.IsFalse(ArtworkColours.IsLight(ArtworkColours.BarTint(0xE81123, lightTheme: false)));
        var shades = ArtworkColours.ShadesOf(0x0078D4);
        Assert.IsTrue(ArtworkColours.IsLight(shades.Light3));
        Assert.IsFalse(ArtworkColours.IsLight(shades.Dark3));
    }
}
