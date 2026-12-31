using System;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class ExtensionActionTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [TestMethod]
    public void Of_ReadsWhatARequestAsksFor()
    {
        var queue = ExtensionAction.Of("host.queuePaths", Json("""{"paths":["a.mp3"," ","b.mp3"],"startIndex":1}"""))!;
        Assert.AreEqual(ExtensionActionKind.Queue, queue.Do);
        CollectionAssert.AreEqual(new[] { "a.mp3", "b.mp3" }, queue.Paths);
        Assert.AreEqual(1, queue.StartIndex);

        var notice = ExtensionAction.Of("host.showNotice", Json("""{"message":"Saved"}"""))!;
        Assert.AreEqual("Saved", notice.Message);
        Assert.IsNull(notice.Glyph);

        Assert.AreEqual(1500, ExtensionAction.Of("player.seek", Json("""{"positionMs":1500}"""))!.PositionMs);
        Assert.IsTrue(ExtensionAction.Of("player.openSettings", Json("""{"page":"lyrics"}"""))!.IsLyrics);
    }

    [TestMethod]
    public void Of_WorksWithoutAPayload()
    {
        Assert.AreEqual(ExtensionActionKind.PickFiles, ExtensionAction.Of("player.openMedia", null)!.Do);
        Assert.AreEqual(ExtensionActionKind.CloseSidebar, ExtensionAction.Of("player.closeSidebar", default(JsonElement))!.Do);
        Assert.AreEqual(0, ExtensionAction.Of("player.writeWithPlaybackPaused", null)!.Paths.Length);
        Assert.IsNull(ExtensionAction.Of("host.openPaths", null));
        Assert.IsNull(ExtensionAction.Of("player.somethingElse", null));
    }

    [TestMethod]
    public void SettingsRenewal_NamesEveryPart()
    {
        CollectionAssert.AreEqual(
            new[] { RenewedPart.Theme, RenewedPart.Crossfade, RenewedPart.Sound },
            SettingsRenewal.Of(["Player.Crossfade.Enabled", "App.Theme"], hasSound: true));
    }

    [TestMethod]
    public void Cards_PlayAndOfferWhatTheirKindAllows()
    {
        var song = new StreamingHomeItem("12", "T", "A", null, "https://e.example/a", null, default, 0, 0, StreamingItemKind.Track, StreamingProvider.AppleMusic);
        Assert.AreEqual((true, (string?)null), StreamingCards.PlaysAs(song));
        var album = song with { Kind = StreamingItemKind.Album };
        Assert.AreEqual((false, "https://e.example/a"), StreamingCards.PlaysAs(album));
        Assert.AreEqual((false, (string?)null), StreamingCards.PlaysAs(album with { ExternalUrl = null }));
        Assert.AreEqual(LibraryHubKind.Albums, StreamingCards.MenuOf(album).Kind);
        Assert.AreEqual(LibraryHubKind.Songs, StreamingCards.MenuOf(album, isRow: true).Kind);
    }

    [TestMethod]
    public void Pages_AreKeptForAWhile()
    {
        Assert.IsFalse(StreamingCards.IsFresh(null));
        Assert.IsTrue(StreamingCards.IsFresh(TimeSpan.FromMinutes(5)));
        StreamingProvider[] both = [StreamingProvider.Spotify, StreamingProvider.AppleMusic];
        CollectionAssert.AreEqual(both, StreamingCards.ServicesToShow(null, both));
        CollectionAssert.AreEqual(new[] { StreamingProvider.AppleMusic }, StreamingCards.ServicesToShow(StreamingProvider.AppleMusic, both));
        Assert.AreEqual(0, StreamingCards.ServicesToShow(StreamingProvider.Spotify, []).Length);
        Assert.AreEqual(new QueueWindow(975, 200, 25), QueueEdits.Window(3000, 1000));
    }

    [TestMethod]
    public void CoverSample_IsNullForWhatIsNoPicture() => Assert.IsNull(CoreFiles.CoverSample([1, 2, 3]));
}
