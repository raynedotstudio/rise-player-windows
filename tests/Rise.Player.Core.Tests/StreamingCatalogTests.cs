using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class StreamingCatalogTests
{
    [TestMethod]
    public void Results_AreFoundByKind()
    {
        var album = new StreamingHomeItem("1", "1", "", null, null, null, default, 0, 0, StreamingItemKind.Album, StreamingProvider.AppleMusic);
        var results = new StreamingSearchResults { Albums = [album] };
        Assert.AreEqual(album, results.Of(SearchCategory.Albums).Single());
        Assert.AreEqual(0, results.Of(SearchCategory.Songs).Count);
        Assert.AreEqual(0, results.Of(SearchCategory.All).Count);
    }
}
