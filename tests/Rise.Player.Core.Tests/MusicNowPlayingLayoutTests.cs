using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class MusicNowPlayingLayoutTests
{
    [TestMethod]
    public void WideAndTallAreaPlacesInfoBesideArtwork()
    {
        var result = MusicNowPlayingLayout.Calculate(1200, 600, 300, 120);

        Assert.AreEqual(MusicInfoPlacement.Beside, result.Placement);
        Assert.AreEqual(24, result.ColumnSpacing);
        Assert.AreEqual(0, result.RowSpacing);
    }

    [TestMethod]
    public void SideBySideArtworkIsCappedAt320()
    {
        var result = MusicNowPlayingLayout.Calculate(2000, 2000, 300, 120);

        Assert.AreEqual(320, result.ArtworkSize);
    }

    [TestMethod]
    public void ArtworkGrowsAndShrinksWithTheChosenSize()
    {
        Assert.AreEqual(480, MusicNowPlayingLayout.Calculate(2000, 2000, 300, 120, scale: 1.5).ArtworkSize);
        Assert.AreEqual(240, MusicNowPlayingLayout.Calculate(2000, 2000, 300, 120, scale: 0.75).ArtworkSize);
    }

    [TestMethod]
    public void InfoGoesBelowWhenAskedAndThereIsRoom()
    {
        Assert.AreEqual(MusicInfoPlacement.Below, MusicNowPlayingLayout.Calculate(1200, 600, 300, 120, wanted: MusicInfoPlacement.Below).Placement);
        Assert.AreEqual(MusicInfoPlacement.Beside, MusicNowPlayingLayout.Calculate(1200, 200, 300, 120, wanted: MusicInfoPlacement.Below).Placement);
        Assert.AreEqual(MusicInfoPlacement.Below, MusicNowPlayingLayout.Calculate(300, 300, 300, 80, wanted: MusicInfoPlacement.Beside).Placement);
    }

    [TestMethod]
    public void ShortAreaStacksInfoBelowArtwork()
    {
        var result = MusicNowPlayingLayout.Calculate(300, 300, 300, 80);

        Assert.AreEqual(MusicInfoPlacement.Below, result.Placement);
        Assert.AreEqual(14, result.RowSpacing);
        Assert.AreEqual(0, result.ColumnSpacing);
        Assert.AreEqual(300, result.InfoMaxWidth);
    }

    [TestMethod]
    public void StackedArtworkIsCappedAt260()
    {
        var result = MusicNowPlayingLayout.Calculate(300, 900, 300, 80);

        Assert.AreEqual(MusicInfoPlacement.Below, result.Placement);
        Assert.AreEqual(260, result.ArtworkSize);
    }

    [TestMethod]
    public void NarrowAreaFallsBackToArtworkOnly()
    {
        var result = MusicNowPlayingLayout.Calculate(120, 200, 300, 80);

        Assert.AreEqual(MusicInfoPlacement.ArtworkOnly, result.Placement);
        Assert.AreEqual(120, result.ArtworkSize);
    }

    [TestMethod]
    public void ArtworkOnlyNeverGoesBelowMinimum()
    {
        var result = MusicNowPlayingLayout.Calculate(50, 50, 300, 80);

        Assert.AreEqual(MusicInfoPlacement.ArtworkOnly, result.Placement);
        Assert.AreEqual(80, result.ArtworkSize);
    }

    [TestMethod]
    public void SideBySideInfoWidthLeavesRoomForArtwork()
    {
        var result = MusicNowPlayingLayout.Calculate(1000, 600, 300, 120);

        Assert.AreEqual(MusicInfoPlacement.Beside, result.Placement);
        Assert.AreEqual(1000 - result.ArtworkSize - 24, result.InfoMaxWidth, 0.001);
    }
}
