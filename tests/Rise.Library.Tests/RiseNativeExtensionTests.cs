using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.Library.Tests;

/// <summary>
/// Runs the sample extension. Build it first, in <c>rise-player-core</c>: <c>cargo build --profile quick -p rise-extension-sample</c>.
/// </summary>
[TestClass]
public sealed class RiseNativeExtensionTests
{
    private readonly ConcurrentQueue<(RiseExtensionAsked Asked, string Name, string? Json, ulong Token)> heard = new();

    [TestMethod]
    public void TheSampleExtensionAndThePlayerTalk()
    {
        if (SampleLibrary() is not { } library)
        {
            Assert.Inconclusive("The sample extension has not been built.");
            return;
        }
        var extension = new RiseNativeExtension(library, Path.GetTempPath(), (asked, name, json, token) => heard.Enqueue((asked, name, json, token)));
        Assert.IsTrue(heard.IsEmpty, "nothing of it runs before it is started");

        extension.Start();
        var said = heard.ToArray();
        CollectionAssert.AreEqual(new[] { "stats.summary", "stats.show" }, said.Where(s => s.Asked == RiseExtensionAsked.Handle).Select(s => s.Name).ToArray());
        Assert.AreEqual("player.currentMedia", said.Single(s => s.Asked == RiseExtensionAsked.Subscribe).Name);
        Assert.AreEqual("stats.ready", said.Single(s => s.Asked == RiseExtensionAsked.Raise).Name);
        StringAssert.Contains(said.Single(s => s.Asked == RiseExtensionAsked.AddMenuItem).Json, "\"title\":\"Listening stats\"");
        heard.Clear();

        extension.Deliver("player.currentMedia", "{\"path\":\"a.flac\",\"artist\":\"Björk\"}");
        extension.Invoke("stats.summary", null, 7);
        var answer = heard.Single();
        Assert.AreEqual((RiseExtensionAsked.Complete, 7ul), (answer.Asked, answer.Token));
        StringAssert.Contains(answer.Json, "\"tracks\":1");
        StringAssert.Contains(answer.Json, "Björk");
        heard.Clear();

        extension.Invoke("stats.show", null, 8);
        Assert.AreEqual("host.showNotice", heard.Single(s => s.Asked == RiseExtensionAsked.Request).Name);
        extension.Reply(heard.First(s => s.Asked == RiseExtensionAsked.Request).Token, null);
    }

    [TestMethod]
    public void AFileThatIsNoExtensionIsRefused()
    {
        var file = Path.GetTempFileName();
        try
        {
            Assert.ThrowsExactly<RiseCoreException>(() => new RiseNativeExtension(file, "", (_, _, _, _) => { }));
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string? SampleLibrary()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            var target = Path.Combine(folder.FullName, "rise-player-core", "target");
            if (!Directory.Exists(target)) continue;
            string[] names = ["rise_extension_sample.dll", "librise_extension_sample.so", "librise_extension_sample.dylib"];
            return new[] { "quick", "debug", "release" }
                .SelectMany(profile => names.Select(name => Path.Combine(target, profile, name)))
                .FirstOrDefault(File.Exists);
        }
        return null;
    }
}
