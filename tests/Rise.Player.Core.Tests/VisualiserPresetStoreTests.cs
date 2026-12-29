using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Visualiser;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class VisualiserPresetStoreTests
{
    private string root = "";
    private string data = "";

    private string Folder => Path.Combine(root, "Visualisers");

    [TestInitialize]
    public void MakeFolders()
    {
        root = Path.Combine(Path.GetTempPath(), $"rise-presets-{Guid.NewGuid():N}");
        data = Path.Combine(root, "ExtensionData", "risems-ex-visualiser");
        Directory.CreateDirectory(data);
    }

    [TestCleanup]
    public void RemoveFolders() => Directory.Delete(root, recursive: true);

    private string Source(string folder, string name, string content)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, folder)).FullName, name);
        File.WriteAllText(path, content);
        return path;
    }

    [TestMethod]
    public void EveryImportedPresetIsKeptAndTheLastIsChosen()
    {
        var store = new PresetStore(data);
        Assert.IsNull(store.Chosen(store.All()));

        store.Import(Source("from", "Zoom.milk", "zoom"));
        store.Import(Source("from", "Atoms.AVS", "atoms"));
        Assert.IsNull(store.Import(Source("from", "Notes.txt", "notes")));

        CollectionAssert.AreEqual(new[] { "Atoms", "Zoom" }, store.All().Select(preset => preset.Name).ToArray());
        Assert.AreEqual("Atoms.AVS", store.Chosen(store.All())?.Id);
        Assert.IsTrue(File.Exists(Path.Combine(Folder, "Zoom.milk")));
    }

    [TestMethod]
    public void AnotherPresetOfTheSameNameReplacesNothing()
    {
        var store = new PresetStore(data);
        store.Import(Source("from", "Zoom.milk", "zoom"));
        Assert.AreEqual("Zoom (2).milk", store.Import(Source("other", "Zoom.milk", "another"))?.Id);
        Assert.AreEqual("Zoom.milk", store.Import(Source("again", "Zoom.milk", "zoom"))?.Id);
        Assert.AreEqual("Zoom.milk", store.Import(Path.Combine(Folder, "Zoom.milk"))?.Id);
        Assert.AreEqual(2, store.All().Length);
    }

    [TestMethod]
    public void TheChoiceIsRememberedUntilItsFileIsGone()
    {
        var store = new PresetStore(data);
        store.Import(Source("from", "Atoms.avs", "atoms"));
        store.Import(Source("from", "Zoom.milk", "zoom"));
        Assert.IsNull(store.Choose("Missing.milk"));

        var next = new PresetStore(data);
        Assert.AreEqual("Zoom.milk", next.Chosen(next.All())?.Id);
        File.Delete(Path.Combine(Folder, "Zoom.milk"));
        Assert.AreEqual("Atoms.avs", next.Chosen(next.All())?.Id);
    }

    [TestMethod]
    public void ThePresetOfEarlierVersionsMovesAndStaysChosen()
    {
        var old = Path.Combine("ExtensionData", "risems-ex-visualiser", "Visualisers");
        Source(old, "$$$ Mashup (59).milk", "mashup");
        Source("Visualisers", "Atoms.avs", "atoms");

        var store = new PresetStore(data);

        Assert.AreEqual("$$$ Mashup (59).milk", store.Chosen(store.All())?.Id);
        Assert.AreEqual("mashup", File.ReadAllText(Path.Combine(Folder, "$$$ Mashup (59).milk")));
        Assert.IsFalse(Directory.Exists(Path.Combine(root, old)));
    }
}
