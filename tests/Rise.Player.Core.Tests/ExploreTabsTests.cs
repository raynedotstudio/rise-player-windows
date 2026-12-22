using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public class ExploreTabsTests
{
    [TestMethod]
    [DataRow(StreamingProvider.AppleMusic)]
    [DataRow(StreamingProvider.Spotify)]
    public void For_FusedLibrary_LeavesOutOnlyTheLibraryTab(StreamingProvider provider)
    {
        var separate = ExploreTabs.For(provider, isFused: false);

        CollectionAssert.Contains(separate.ToArray(), ExploreTab.Library);
        CollectionAssert.AreEqual(
            separate.Where(tab => tab != ExploreTab.Library).ToArray(),
            ExploreTabs.For(provider, isFused: true).ToArray());
    }

    [TestMethod]
    public void For_SignedOut_HasNoTabs() => Assert.AreEqual(0, ExploreTabs.For(null, isFused: false).Count);
}
