using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class SidebarLayoutTests
{
    [TestMethod]
    public void Read_KeepsWhatEarlierBuildsSaved()
    {
        var layout = SidebarLayout.Read("""
            [{"Id":"videos","Visible":false,"ShowHeader":true,"Items":[]},
             {"Id":"music","Visible":true,"ShowHeader":false,"Items":[{"Id":"artists","Visible":false},{"Id":"bogus","Visible":true}]}]
            """);

        CollectionAssert.AreEqual(new[] { "videos", "music", "general" }, layout.Select(s => s.Id).ToArray());
        Assert.IsFalse(layout[0].Visible);
        Assert.IsFalse(layout[1].ShowHeader);
        CollectionAssert.AreEqual(new[] { "explore", "songs", "albums", "artists" }, layout[1].Items.Select(i => i.Id).ToArray());
        Assert.IsFalse(layout[1].Items[3].Visible);
    }

    [TestMethod]
    public void Format_IsReadBack()
    {
        var layout = SidebarLayout.Default();
        layout[0].Items[0].Visible = false;

        var restored = SidebarLayout.Read(SidebarLayout.Format(layout));

        Assert.AreEqual(layout[0].Items[0].Id, restored[0].Items[0].Id);
        Assert.IsFalse(restored[0].Items[0].Visible);
    }

    [TestMethod]
    [DataRow("{not json")]
    [DataRow("   ")]
    public void Read_DamagedText_GivesTheDefaultLayout(string text)
    {
        CollectionAssert.AreEqual(SidebarLayout.Default().Select(s => s.Id).ToArray(), SidebarLayout.Read(text).Select(s => s.Id).ToArray());
    }
}
