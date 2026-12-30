using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class PlayerThemePaletteTests
{
    [TestMethod]
    public void LightOmbreUsesWhiteStops()
    {
        var palette = PlayerThemePalette.Ombre(lightTheme: true);

        Assert.AreEqual(new ArgbColor(0xCC, 0xFF, 0xFF, 0xFF), palette.TopStart);
        Assert.AreEqual(new ArgbColor(0xE6, 0xFF, 0xFF, 0xFF), palette.BottomEnd);
    }

    [TestMethod]
    public void DarkOmbreUsesBlackStops()
    {
        var palette = PlayerThemePalette.Ombre(lightTheme: false);

        Assert.AreEqual(new ArgbColor(0x99, 0x00, 0x00, 0x00), palette.TopStart);
        Assert.AreEqual(new ArgbColor(0xB8, 0x00, 0x00, 0x00), palette.BottomEnd);
    }
}
