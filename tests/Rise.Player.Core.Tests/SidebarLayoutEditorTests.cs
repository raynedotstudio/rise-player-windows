using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class SidebarLayoutEditorTests
{
    private static string In(List<SidebarEntry> layout, string group) =>
        string.Join(' ', SidebarLayout.ItemsOf(layout, group).Select(entry => entry.Id));

    [TestMethod]
    [DataRow(SidebarEdit.Top, "artists songs albums")]
    [DataRow(SidebarEdit.Up, "artists songs albums")]
    [DataRow(SidebarEdit.Down, "songs albums artists")]
    [DataRow(SidebarEdit.Bottom, "songs albums artists")]
    public void Apply_MovesAPageWithinItsGroup(SidebarEdit edit, string order) =>
        Assert.AreEqual(order, In(SidebarLayoutEditor.Apply(SidebarLayout.Default(), "artists", edit)!, SidebarLayout.Music));

    [TestMethod]
    public void Apply_UnknownPage_IsNull() => Assert.IsNull(SidebarLayoutEditor.Apply(SidebarLayout.Default(), "missing", SidebarEdit.Top));

    [TestMethod]
    [DataRow("videos")]
    [DataRow(SidebarLayout.Music)]
    public void Apply_HidesAPageOrAGroup(string id)
    {
        var layout = SidebarLayoutEditor.Apply(SidebarLayout.Default(), id, SidebarEdit.Hide)!;

        Assert.AreEqual(id, SidebarLayout.All(layout).Single(own => !own.Entry.Visible).Entry.Id);
    }

    [TestMethod]
    public void Place_PutsAnEntryBetweenTheGroups_AndItIsKeptThere()
    {
        var layout = SidebarLayoutEditor.Place(SidebarLayout.Default(), "songs", SidebarLayout.Root, SidebarLayout.Library)!;
        layout = SidebarLayoutEditor.Place(layout, "home", SidebarLayout.Music, null)!;

        layout = SidebarLayout.Read(SidebarLayout.Format(layout));

        Assert.AreEqual("explore search playlists group:devices songs group:library", In(layout, SidebarLayout.Root));
        Assert.AreEqual("artists albums home", In(layout, SidebarLayout.Music));
        Assert.IsNull(SidebarLayoutEditor.Place(layout, "missing", SidebarLayout.Music, null));
        Assert.IsNull(SidebarLayoutEditor.Place(layout, SidebarLayout.Library, SidebarLayout.Music, null));
    }

    [TestMethod]
    public void AddGroup_IsKept_AndRemovingItPutsItsPagesBack()
    {
        var layout = SidebarLayoutEditor.AddGroup(SidebarLayout.Default(), "Mine")!;
        var id = layout[^1].Id;
        layout = SidebarLayoutEditor.RenameGroup(SidebarLayoutEditor.Place(layout, "songs", id, null)!, id, "Ours")!;

        layout = SidebarLayout.Read(SidebarLayout.Format(layout));

        Assert.AreEqual("Ours", layout[^1].Group!.Name);
        Assert.AreEqual("songs", In(layout, id));
        layout = SidebarLayoutEditor.RemoveGroup(layout, id)!;
        Assert.AreEqual(SidebarLayout.Format(SidebarLayout.Default()), SidebarLayout.Format(layout));
        Assert.IsNull(SidebarLayoutEditor.RemoveGroup(layout, SidebarLayout.Music));
    }
}
