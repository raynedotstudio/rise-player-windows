using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.Library.Tests;

[TestClass]
public sealed class RiseStreamsTests
{
    [TestMethod]
    public void PlansAndReadsStreams()
    {
        Assert.AreEqual(StreamPlan.Passthrough, RiseStreams.Plan("https://music.youtube.com/watch?v=dQw4w9WgXcQ"));
        Assert.AreEqual(StreamPlan.SmoothManifest, RiseStreams.Plan("https://cdn.example/a.ism/Manifest"));
        Assert.AreEqual(StreamPlan.Inspect, RiseStreams.Plan("https://example.com/watch/1"));
        Assert.AreEqual(StreamResponseKind.Html, RiseStreams.ResponseKind("text/html"));
        Assert.AreEqual(StreamResponseKind.Media, RiseStreams.ResponseKind(null));
        Assert.IsTrue(RiseStreams.HasDrm("#EXT-X-KEY:METHOD=SAMPLE-AES"));
        Assert.AreEqual("https://site.example/og.mp4",
            RiseStreams.ExtractMediaUrl("<meta property=\"og:video\" content=\"/og.mp4\">", "https://site.example/page"));
        Assert.IsNull(RiseStreams.ExtractMediaUrl("<p>none</p>", "https://site.example/"));

        var now = DateTimeOffset.FromUnixTimeSeconds(1_000_000);
        var signed = RiseStreams.UsableUntil("https://r.googlevideo.com/videoplayback?expire=1003600", now);
        Assert.AreEqual(1_003_000, signed.ToUnixTimeSeconds());
    }

    [TestMethod]
    public void ResolutionCacheRemembersAcrossOpens()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"rise-matches-{Guid.NewGuid():N}");
        var file = Path.Combine(dir, "matches.json");
        try
        {
            var duration = TimeSpan.FromSeconds(212);
            using (var cache = RiseResolutionCache.Open(file))
            {
                Assert.IsNull(cache.Get("Song", "Artist", "Album", duration));
                cache.Put("Song", "Artist", "Album", duration, "dQw4w9WgXcQ");
                Assert.ThrowsException<RiseCoreException>(() => cache.Put("Song", null, null, duration, "bad"));
            }
            using var reopened = RiseResolutionCache.Open(file);
            Assert.AreEqual("dQw4w9WgXcQ", reopened.Get(" song ", "ARTIST", "album", duration));
            reopened.Remove("Song", "Artist", "Album", duration);
            Assert.IsNull(reopened.Get("Song", "Artist", "Album", duration));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
