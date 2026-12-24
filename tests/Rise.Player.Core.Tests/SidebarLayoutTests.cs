using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class SidebarLayoutTests
{
    [TestMethod]
    public void Normalise_NullStored_ReturnsDefaultLayout()
    {
        var layout = SidebarLayout.Normalise(null);

        CollectionAssert.AreEqual(SidebarLayout.Default().Select(s => s.Id).ToArray(), layout.Select(s => s.Id).ToArray());
    }

    [TestMethod]
    public void Normalise_DropsUnknownItemsAndPutsMissingOnesWhereTheyBelong()
    {
        var stored = new List<SidebarSection>
        {
            new()
            {
                Id = SidebarLayout.SectionMusic,
                Items = new List<SidebarItem> { new() { Id = "artists" }, new() { Id = "bogus" } },
            },
        };

        var layout = SidebarLayout.Normalise(stored);
        var music = layout.First(s => s.Id == SidebarLayout.SectionMusic);

        CollectionAssert.AreEqual(new[] { "explore", "songs", "albums", "artists" }, music.Items.Select(i => i.Id).ToArray());
    }

    [TestMethod]
    public void Normalise_KeepsStoredVisibilityAndSectionOrder()
    {
        var stored = new List<SidebarSection>
        {
            new() { Id = SidebarLayout.SectionVideos, Visible = false },
            new() { Id = SidebarLayout.SectionGeneral },
        };

        var layout = SidebarLayout.Normalise(stored);

        Assert.AreEqual(SidebarLayout.SectionVideos, layout[0].Id);
        Assert.IsFalse(layout[0].Visible);
        Assert.AreEqual(SidebarLayout.SectionGeneral, layout[1].Id);
    }

    [TestMethod]
    public void Normalise_DropsDuplicateSections()
    {
        var stored = new List<SidebarSection>
        {
            new() { Id = SidebarLayout.SectionMusic },
            new() { Id = SidebarLayout.SectionMusic, Visible = false },
        };

        var layout = SidebarLayout.Normalise(stored);

        Assert.AreEqual(3, layout.Count);
        Assert.IsTrue(layout.First(s => s.Id == SidebarLayout.SectionMusic).Visible);
    }

    [TestMethod]
    public void SerialiseDeserialise_RoundTripsLayout()
    {
        var layout = SidebarLayout.Default();
        layout[0].Items[0].Visible = false;

        var restored = SidebarLayout.Deserialise(SidebarLayout.Serialise(layout));

        Assert.IsNotNull(restored);
        Assert.AreEqual(layout[0].Items[0].Id, restored[0].Items[0].Id);
        Assert.IsFalse(restored[0].Items[0].Visible);
    }

    [TestMethod]
    public void Deserialise_InvalidJson_ReturnsNull()
    {
        Assert.IsNull(SidebarLayout.Deserialise("{not json"));
    }

    [TestMethod]
    public void Deserialise_BlankInput_ReturnsNull()
    {
        Assert.IsNull(SidebarLayout.Deserialise("   "));
    }
}
