using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class SidebarLayoutEditorTests
{
    [TestMethod]
    [DataRow(SidebarEdit.Top, "albums explore songs artists")]
    [DataRow(SidebarEdit.Up, "explore albums songs artists")]
    [DataRow(SidebarEdit.Down, "explore songs artists albums")]
    [DataRow(SidebarEdit.Bottom, "explore songs artists albums")]
    public void Apply_MovesTheItemWithinItsSection(SidebarEdit edit, string order)
    {
        var layout = SidebarLayoutEditor.Apply(SidebarLayout.Default(), SidebarLayout.SectionMusic, "albums", edit)!;

        Assert.AreEqual(order, string.Join(' ', layout.First(s => s.Id == SidebarLayout.SectionMusic).Items.Select(i => i.Id)));
    }

    [TestMethod]
    public void Apply_UnknownItem_IsNull() =>
        Assert.IsNull(SidebarLayoutEditor.Apply(SidebarLayout.Default(), SidebarLayout.SectionMusic, "missing", SidebarEdit.Top));

    [TestMethod]
    public void Apply_HidesAnItemOrItsSection()
    {
        var layout = SidebarLayoutEditor.Apply(SidebarLayout.Default(), SidebarLayout.SectionVideos, "videos", SidebarEdit.HideItem)!;
        Assert.IsFalse(layout.First(s => s.Id == SidebarLayout.SectionVideos).Items.Single().Visible);

        layout = SidebarLayoutEditor.Apply(layout, SidebarLayout.SectionMusic, "songs", SidebarEdit.HideSection)!;
        Assert.IsFalse(layout.First(s => s.Id == SidebarLayout.SectionMusic).Visible);
        Assert.IsTrue(layout.First(s => s.Id == SidebarLayout.SectionGeneral).Visible);
    }
}
