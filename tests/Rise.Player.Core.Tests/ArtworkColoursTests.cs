using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class ArtworkColoursTests
{
    [TestMethod]
    public void PicturesGiveTheirColours()
    {
        byte[] redAndGrey = [30, 30, 230, 255, 128, 128, 128, 255, 30, 30, 230, 255, 128, 128, 128, 255];
        Assert.AreEqual(0xE61E1E, ArtworkColours.Accent(redAndGrey, 2));
        Assert.IsNotNull(ArtworkColours.PageBackground(redAndGrey, 2));
        byte[] grey = [128, 128, 128, 255];
        Assert.IsNull(ArtworkColours.Accent(grey, 1));
        Assert.IsNull(ArtworkColours.PageBackground(grey, 1));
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
