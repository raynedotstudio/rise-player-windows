using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AppleMusicBridgeMessageTests
{
    [TestMethod]
    public void TryParse_ReadsWarmUpReport()
    {
        Assert.IsTrue(AppleMusicBridgeMessage.TryParse("""{"type":"warmedUp","startMs":812.4,"message":"played and paused song 1"}""", out var message));
        Assert.AreEqual(AppleMusicBridgeMessageKind.WarmedUp, message.Kind);
        Assert.AreEqual(812, message.StartMs);
        Assert.AreEqual("played and paused song 1", message.Message);
    }

    [TestMethod]
    public void TryParse_ReadsRenewedSession()
    {
        Assert.IsTrue(AppleMusicBridgeMessage.TryParse("""{"type":"session","developerToken":"dev","userToken":"user","storefront":"gb"}""", out var message));
        Assert.AreEqual(AppleMusicBridgeMessageKind.Session, message.Kind);
        Assert.AreEqual("dev", message.DeveloperToken);
        Assert.AreEqual("user", message.UserToken);
        Assert.AreEqual("gb", message.Storefront);
    }

    [TestMethod]
    public void TryParse_ReadsStateMessages()
    {
        Assert.IsTrue(AppleMusicBridgeMessage.TryParse("""{"type":"state","playing":true,"positionMs":1234.6,"durationMs":250051}""", out var message));

        Assert.AreEqual(AppleMusicBridgeMessageKind.State, message.Kind);
        Assert.IsTrue(message.IsPlaying);
        Assert.AreEqual(1235, message.PositionMs);
        Assert.AreEqual(250051, message.DurationMs);
    }

    [TestMethod]
    public void TryParse_ReadsLoadedMetadata()
    {
        const string json = """{"type":"loaded","requestId":"7","title":"Alone Again","artist":"The Weeknd","album":"After Hours","catalogDurationMs":250051}""";

        Assert.IsTrue(AppleMusicBridgeMessage.TryParse(json, out var message));

        Assert.AreEqual(AppleMusicBridgeMessageKind.Loaded, message.Kind);
        Assert.AreEqual("7", message.RequestId);
        Assert.AreEqual("Alone Again", message.Title);
        Assert.AreEqual("The Weeknd", message.Artist);
        Assert.AreEqual("After Hours", message.Album);
        Assert.AreEqual(250051, message.CatalogDurationMs);
    }

    [TestMethod]
    public void TryParse_ReadsReadyAuthorization()
    {
        Assert.IsTrue(AppleMusicBridgeMessage.TryParse("""{"type":"ready","authorized":true}""", out var signedIn));
        Assert.IsTrue(AppleMusicBridgeMessage.TryParse("""{"type":"ready","authorized":"yes"}""", out var notBoolean));

        Assert.IsTrue(signedIn.IsAuthorized);
        Assert.IsFalse(notBoolean.IsAuthorized);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("{ broken")]
    [DataRow("""{"type":"unknown"}""")]
    [DataRow("\"just a string\"")]
    public void TryParse_RejectsUnknownOrMalformedMessages(string? json)
    {
        Assert.IsFalse(AppleMusicBridgeMessage.TryParse(json, out _));
    }

    [TestMethod]
    [DataRow(250_000L, 30_000L, true)]
    [DataRow(250_000L, 250_000L, false)]
    [DataRow(32_000L, 30_000L, false)]
    [DataRow(250_000L, 0L, false)]
    public void IsPreviewOnly_FlagsShortClipsOfLongSongs(long catalogMs, long playbackMs, bool expected)
    {
        Assert.AreEqual(expected, AppleMusicPlaybackRules.IsPreviewOnly(catalogMs, playbackMs));
    }

    [TestMethod]
    [DataRow(10_400L, 10_000L, true, true, 10_400L)]   // rounded-down report while playing: keep the clock
    [DataRow(10_400L, 10_600L, true, true, 10_600L)]   // report ahead of the clock: catch up
    [DataRow(10_400L, 3_000L, true, true, 3_000L)]     // a real jump back (seek): follow it
    [DataRow(10_400L, 10_000L, true, false, 10_000L)]  // paused: the player's position is exact
    [DataRow(0L, 250L, false, true, 250L)]             // first report starts the clock
    public void ReconcilePosition_NeverStepsBackForRounding(long clockMs, long reportedMs, bool clockRunning, bool isPlaying, long expected)
    {
        Assert.AreEqual(expected, AppleMusicPlaybackRules.ReconcilePosition(clockMs, reportedMs, clockRunning, isPlaying));
    }
}
