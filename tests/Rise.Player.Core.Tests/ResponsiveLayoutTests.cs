using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class ResponsiveLayoutTests
{
    [TestMethod]
    public void WideWindowKeepsRequestedSidebarWithinLimits()
    {
        Assert.AreEqual(360, ResponsiveLayout.ClampSidebarWidth(360, 1200));
        Assert.AreEqual(720, ResponsiveLayout.ClampSidebarWidth(900, 1200));
    }

    [TestMethod]
    public void DockedSidebarLeavesMinimumContentWidth()
    {
        // An 800 px window keeps 420 px for content, so a wider sidebar request stops at 380 px.
        var width = ResponsiveLayout.ClampSidebarWidth(600, 800);
        Assert.AreEqual(380, width, 0.001);
    }

    [TestMethod]
    public void NarrowWindowSplitsSpaceWithoutClippingContent()
    {
        foreach (var window in new[] { 480.0, 560.0, 700.0 })
        {
            var sidebar = ResponsiveLayout.ClampSidebarWidth(600, window);
            Assert.IsTrue(sidebar >= ResponsiveLayout.MinimumSidebarWidth, $"sidebar too small at {window}");
            Assert.IsTrue(window - sidebar >= ResponsiveLayout.MinimumContentWidth, $"content too small at {window}");
        }
    }

    [TestMethod]
    public void CompactPlayerMetricsShrinkPaddingAndUseSmallMargins()
    {
        var metrics = ResponsiveLayout.ForPlayerPage(480, 260);

        Assert.IsTrue(metrics.CompactLayout);
        Assert.AreEqual(8, metrics.PagePadding);
        Assert.AreEqual(8, metrics.HorizontalMargin);
        Assert.AreEqual(10, metrics.ControlsPadding);
        Assert.AreEqual(8, metrics.CardMargin);
    }

    [TestMethod]
    public void WidePlayerMetricsKeepFullSizes()
    {
        var metrics = ResponsiveLayout.ForPlayerPage(1400, 1040);

        Assert.IsFalse(metrics.CompactLayout);
        Assert.AreEqual(16, metrics.PagePadding);
        Assert.AreEqual(24, metrics.MusicMargin);
        Assert.AreEqual(16, metrics.ControlsPadding);
    }

    [TestMethod]
    [DataRow(300, 112)]
    [DataRow(500, 144)]
    [DataRow(800, 180)]
    public void DetailArtworkScalesWithContentWidth(double width, double expected)
    {
        Assert.AreEqual(expected, ResponsiveLayout.DetailArtworkSize(width));
    }
}
