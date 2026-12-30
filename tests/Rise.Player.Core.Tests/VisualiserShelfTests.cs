using System;
using System.IO;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class VisualiserShelfTests
{
    [TestMethod]
    public void EveryKindOfSubjectIsUnderstood()
    {
        var root = Path.Combine(Path.GetTempPath(), $"rise-shelf-{Guid.NewGuid():N}");
        var shelf = new VisualiserShelf(Path.Combine(root, "ExtensionData", "visualiser"), Path.Combine(root, "cache"));
        var pictures = Directory.CreateDirectory(Path.Combine(root, "cache", "pictures")).FullName;
        try
        {
            File.WriteAllText(Path.Combine(pictures, "effect-Bars-2.jpg"), "");
            Assert.AreEqual(Path.Combine(pictures, "effect-Bars-2.jpg"), shelf.KeptPicture(VisualiserSubject.OfEffect("Bars")));
            Assert.IsNull(shelf.KeptPicture(VisualiserSubject.OfStyle(2)));
            Assert.IsNull(shelf.KeptPicture(VisualiserSubject.OfPreset("One.milk")));
            Assert.IsNull(shelf.KeptPicture(VisualiserSubject.Of(new OnlineVisualiser("a", "b", "One.milk", "https://example.com", "", "One"))));
            CollectionAssert.AreEqual(new[] { "One.milk" }, shelf.NewestFirst(["One.milk"]));
            shelf.Remove("One.milk");
            shelf.Tidy();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void ALookIsKeptForTheNextVisualiser()
    {
        VisualiserLooks.Change(JsonDocument.Parse("""{"preset":"C:/a/One.milk","reload":true}""").RootElement);
        Assert.AreEqual("One.milk", VisualiserLooks.PresetId);
        StringAssert.Contains(VisualiserLooks.All, "One.milk");
        Assert.IsFalse(VisualiserLooks.All.Contains("reload", StringComparison.Ordinal));
    }

    [TestMethod]
    public void TheComputerHasFontsAndAnAccentColour()
    {
        CollectionAssert.Contains(new System.Collections.Generic.List<string>(InstalledFonts.Families), "Segoe UI");
        Assert.IsNotNull(ArtworkColours.SystemAccent);
    }
}
