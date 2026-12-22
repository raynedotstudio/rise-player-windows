using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class SidebarLayoutEditorTests
{
    private static List<string> ItemIds(List<SidebarSection> layout, string sectionId) =>
        layout.First(s => s.Id == sectionId).Items.Select(i => i.Id).ToList();

    [TestMethod]
    public void Move_Top_PlacesItemFirstInSection()
    {
        var layout = SidebarLayout.Default();

        var moved = SidebarLayoutEditor.Move(layout, SidebarLayout.SectionMusic, "artists", SidebarMoveKind.Top);

        Assert.IsTrue(moved);
        CollectionAssert.AreEqual(new[] { "artists", "explore", "songs", "albums" }, ItemIds(layout, SidebarLayout.SectionMusic));
    }

    [TestMethod]
    public void Move_Bottom_PlacesItemLastInSection()
    {
        var layout = SidebarLayout.Default();

        SidebarLayoutEditor.Move(layout, SidebarLayout.SectionMusic, "songs", SidebarMoveKind.Bottom);

        CollectionAssert.AreEqual(new[] { "explore", "albums", "artists", "songs" }, ItemIds(layout, SidebarLayout.SectionMusic));
    }

    [TestMethod]
    public void Move_Up_SwapsWithPreviousItem()
    {
        var layout = SidebarLayout.Default();

        SidebarLayoutEditor.Move(layout, SidebarLayout.SectionMusic, "artists", SidebarMoveKind.Up);

        CollectionAssert.AreEqual(new[] { "explore", "songs", "artists", "albums" }, ItemIds(layout, SidebarLayout.SectionMusic));
    }

    [TestMethod]
    public void Move_Up_OnFirstItem_LeavesOrderUnchanged()
    {
        var layout = SidebarLayout.Default();

        SidebarLayoutEditor.Move(layout, SidebarLayout.SectionMusic, "explore", SidebarMoveKind.Up);

        CollectionAssert.AreEqual(new[] { "explore", "songs", "albums", "artists" }, ItemIds(layout, SidebarLayout.SectionMusic));
    }

    [TestMethod]
    public void Move_Down_OnLastItem_LeavesOrderUnchanged()
    {
        var layout = SidebarLayout.Default();

        SidebarLayoutEditor.Move(layout, SidebarLayout.SectionMusic, "artists", SidebarMoveKind.Down);

        CollectionAssert.AreEqual(new[] { "explore", "songs", "albums", "artists" }, ItemIds(layout, SidebarLayout.SectionMusic));
    }

    [TestMethod]
    public void Move_UnknownItem_ReturnsFalse()
    {
        var layout = SidebarLayout.Default();

        var moved = SidebarLayoutEditor.Move(layout, SidebarLayout.SectionMusic, "missing", SidebarMoveKind.Top);

        Assert.IsFalse(moved);
    }

    [TestMethod]
    public void HideItem_MarksItemInvisibleWithoutRemovingIt()
    {
        var layout = SidebarLayout.Default();

        SidebarLayoutEditor.HideItem(layout, SidebarLayout.SectionVideos, "videos");

        var item = layout.First(s => s.Id == SidebarLayout.SectionVideos).Items.Single();
        Assert.AreEqual("videos", item.Id);
        Assert.IsFalse(item.Visible);
    }

    [TestMethod]
    public void HideSection_MarksSectionInvisible()
    {
        var layout = SidebarLayout.Default();

        SidebarLayoutEditor.HideSection(layout, SidebarLayout.SectionMusic);

        Assert.IsFalse(layout.First(s => s.Id == SidebarLayout.SectionMusic).Visible);
        Assert.IsTrue(layout.First(s => s.Id == SidebarLayout.SectionGeneral).Visible);
    }
}
