using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.Library.Tests;

[TestClass]
public sealed class RiseExtensionsTests
{
    [TestMethod]
    public void ParsesNativeAndDotnetManifests()
    {
        var native = RiseExtensions.ParseManifest(
            """{"id":"stats","entry":"stats.dll","apiVersion":2,"runtime":"native","glyph":"E9D9","files":{}}""", 2);
        Assert.AreEqual(ExtensionRuntime.Native, native.Runtime);
        Assert.AreEqual("stats", native.Name);
        Assert.AreEqual("\uE9D9", native.GlyphText);
        CollectionAssert.AreEqual(new[] { $"arch/{RiseExtensions.ProcessRid}/stats.dll", "stats.dll" }, native.EntryCandidates.ToArray());

        var dotnet = RiseExtensions.ParseManifest("""{"id":"lyrics","name":"Lyrics","entry":"Lyrics.dll","apiVersion":2}""", 2);
        Assert.AreEqual(ExtensionRuntime.Dotnet, dotnet.Runtime);
        Assert.IsNull(dotnet.GlyphText);
    }

    [TestMethod]
    public void RejectsManifestsThatBreakTheRules()
    {
        var api = Assert.ThrowsException<RiseCoreException>(() =>
            RiseExtensions.ParseManifest("""{"id":"a","entry":"a.dll","apiVersion":3}""", 2));
        Assert.AreEqual(RiseStatus.InvalidArgument, api.Status);
        StringAssert.Contains(api.Message, "API version 3");

        Assert.ThrowsException<RiseCoreException>(() => RiseExtensions.ParseManifest("""{"id":"a","entry":"../a.dll","apiVersion":2}""", 2));
        Assert.ThrowsException<RiseCoreException>(() => RiseExtensions.ParseManifest("""{"id":"a","entry":"a.txt","apiVersion":2,"runtime":"native"}""", 2));
        Assert.AreEqual(RiseStatus.Parse, Assert.ThrowsException<RiseCoreException>(() => RiseExtensions.ParseManifest("{", 2)).Status);
    }

    [TestMethod]
    public void ReadsGlyphs()
    {
        Assert.AreEqual("\uE8D6", RiseExtensions.Glyph("&#xE8D6;"));
        Assert.AreEqual("\uE8D6", RiseExtensions.Glyph("0xe8d6"));
        Assert.IsNull(RiseExtensions.Glyph("D800"));
        Assert.IsNull(RiseExtensions.Glyph(null));
    }
}
