using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class SidebarLayoutTests
{
    [TestMethod]
    public void Default_HasItsGroups()
    {
        var layout = SidebarLayout.Default();

        Assert.AreEqual("home explore search playlists group:devices group:library", string.Join(' ', layout.Select(entry => entry.Id)));
        Assert.AreEqual("group:music group:videos", string.Join(' ', SidebarLayout.ItemsOf(layout, SidebarLayout.Library).Select(entry => entry.Id)));
        Assert.AreEqual(SidebarLayout.Music, SidebarLayout.GroupOf(layout, "albums"));
        Assert.AreEqual(SidebarLayout.Root, SidebarLayout.GroupOf(layout, "home"));
        Assert.IsTrue(SidebarLayout.Find(layout, SidebarLayout.Music)!.Group!.Collapsible);
        Assert.IsFalse(SidebarLayout.Find(layout, SidebarLayout.Devices)!.Group!.Collapsible);
        Assert.IsNull(SidebarLayout.Find(layout, "network"));
    }

    [TestMethod]
    public void Read_KeepsWhatEarlierBuildsHid()
    {
        var layout = SidebarLayout.Read("""
            [{"Id":"videos","Visible":false,"ShowHeader":true,"Items":[]},
             {"Id":"music","Visible":true,"ShowHeader":false,"Items":[{"Id":"artists","Visible":false},{"Id":"bogus","Visible":true}]}]
            """);

        CollectionAssert.AreEqual(new[] { SidebarLayout.Videos, "artists" },
            SidebarLayout.All(layout).Where(own => !own.Entry.Visible).Select(own => own.Entry.Id).Order().Reverse().ToArray());
    }

    [TestMethod]
    public void Format_IsReadBack()
    {
        var layout = SidebarLayout.Default();
        layout[0].Visible = false;
        var library = SidebarLayout.Find(layout, SidebarLayout.Library)!.Group!;
        library.Collapsible = true;
        library.Expanded = library.ShowHeader = false;

        var restored = SidebarLayout.Read(SidebarLayout.Format(layout));

        Assert.IsFalse(restored[0].Visible);
        library = SidebarLayout.Find(restored, SidebarLayout.Library)!.Group!;
        Assert.IsTrue(library.Collapsible);
        Assert.IsFalse(library.Expanded);
        Assert.IsFalse(library.ShowHeader);
        Assert.AreEqual(SidebarLayout.Format(layout), SidebarLayout.Format(restored));
    }

    [TestMethod]
    [DataRow("{not json")]
    [DataRow("   ")]
    public void Read_DamagedText_GivesTheDefaultLayout(string text) =>
        Assert.AreEqual(SidebarLayout.Format(SidebarLayout.Default()), SidebarLayout.Format(SidebarLayout.Read(text)));
}
