using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public class ExploreTabsTests
{
    [TestMethod]
    [DataRow(StreamingProvider.AppleMusic, ExploreTab.ListenNow)]
    [DataRow(StreamingProvider.Spotify, ExploreTab.Home)]
    public void For_EachService_StartsWithItsHome(StreamingProvider provider, ExploreTab first) =>
        Assert.AreEqual(first, ExploreTabs.For(provider)[0]);

    [TestMethod]
    public void For_BothServices_StartsWithOnePage() =>
        Assert.AreEqual(ExploreTab.Together, ExploreTabs.For(StreamingProvider.Spotify, StreamingProvider.AppleMusic)[0]);

    [TestMethod]
    public void For_SignedOut_HasNoTabs() => Assert.AreEqual(0, ExploreTabs.For().Count);
}
