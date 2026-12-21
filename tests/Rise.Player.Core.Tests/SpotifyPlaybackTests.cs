using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class SpotifyPlaybackTests
{
    private const string TrackId = "4uLU6hMCjMI75M1A2tKUQC";

    [TestMethod]
    public void TrackUri_RoundTrips()
    {
        var path = SpotifyTrackUri.Create(TrackId);
        Assert.AreEqual("spotify:track:" + TrackId, path);
        Assert.IsTrue(SpotifyTrackUri.TryGetTrackId(path, out var id));
        Assert.AreEqual(TrackId, id);
        Assert.AreEqual("https://open.spotify.com/track/" + TrackId, SpotifyTrackUri.WebUrl(TrackId));
    }

    [TestMethod]
    public void TrackUri_RejectsOtherPaths()
    {
        Assert.IsFalse(SpotifyTrackUri.IsSpotifyTrack("spotify:album:" + TrackId));
        Assert.IsFalse(SpotifyTrackUri.IsSpotifyTrack("spotify:track:short"));
        Assert.IsFalse(SpotifyTrackUri.IsSpotifyTrack("spotify:track:4uLU6hMCjMI75M1A2tKU/C"));
        Assert.IsFalse(SpotifyTrackUri.IsSpotifyTrack(@"C:\Music\song.mp3"));
        Assert.IsNull(SpotifyTrackUri.IdFromUri("spotify:episode:" + TrackId));
    }

    [TestMethod]
    public void BridgeMessage_ReadsLoaded()
    {
        const string json = """{"type":"loaded","requestId":"r1","title":"Song","artist":"Band","album":"LP","artworkUrl":"https://i.scdn.co/image/x","durationMs":215000,"startMs":812.6}""";
        Assert.IsTrue(SpotifyBridgeMessage.TryParse(json, out var message));
        Assert.AreEqual(SpotifyBridgeMessageKind.Loaded, message.Kind);
        Assert.AreEqual("r1", message.RequestId);
        Assert.AreEqual("Song", message.Title);
        Assert.AreEqual(215000, message.DurationMs);
        Assert.AreEqual(813, message.StartMs);
    }

    [TestMethod]
    public void BridgeMessage_ReadsTokenAndState()
    {
        Assert.IsTrue(SpotifyBridgeMessage.TryParse("""{"type":"token","accessToken":"abc","clientToken":"ct","expiresAtMs":1800000000000}""", out var token));
        Assert.AreEqual("abc", token.AccessToken);
        Assert.AreEqual(1800000000000, token.ExpiresAtMs);

        Assert.IsTrue(SpotifyBridgeMessage.TryParse("""{"type":"state","playing":true,"positionMs":1500,"durationMs":-3}""", out var state));
        Assert.IsTrue(state.IsPlaying);
        Assert.AreEqual(1500, state.PositionMs);
        Assert.AreEqual(0, state.DurationMs);
    }

    [TestMethod]
    public void BridgeMessage_RejectsUnknownOrMalformed()
    {
        Assert.IsFalse(SpotifyBridgeMessage.TryParse("""{"type":"other"}""", out _));
        Assert.IsFalse(SpotifyBridgeMessage.TryParse("not json", out _));
        Assert.IsFalse(SpotifyBridgeMessage.TryParse("[1]", out _));
    }

    [TestMethod]
    public void PlaylistDetails_ReadsNameOwnerDescriptionAndLargestImage()
    {
        const string json = """
        {"data":{"playlistV2":{
          "name":"Chill Mix",
          "description":"Unwind with <a href=\"spotify:playlist:1\">these</a> &amp; more",
          "ownerV2":{"data":{"name":"Spotify"}},
          "images":{"items":[{"sources":[{"url":"https://small","width":60},{"url":"https://large","width":640}]}]}
        }}}
        """;
        var details = SpotifyCollectionParser.ParsePlaylistDetails(json);
        Assert.IsNotNull(details);
        Assert.AreEqual("Chill Mix", details.Name);
        Assert.AreEqual("Spotify", details.Curator);
        Assert.AreEqual("Unwind with these & more", details.Description);
        Assert.AreEqual("https://large", details.ArtworkUrl);
    }

    [TestMethod]
    public void PlaylistDetails_NullWithoutPlaylist() =>
        Assert.IsNull(SpotifyCollectionParser.ParsePlaylistDetails("""{"data":{}}"""));

    [TestMethod]
    public void AccountPlan_ReadsProduct()
    {
        Assert.AreEqual(SpotifyPlan.Premium, SpotifyAccountParser.ParsePlan("""{"id":"x","product":"premium"}"""));
        Assert.AreEqual(SpotifyPlan.Free, SpotifyAccountParser.ParsePlan("""{"id":"x","product":"free"}"""));
        Assert.AreEqual(SpotifyPlan.Free, SpotifyAccountParser.ParsePlan("""{"id":"x","product":"open"}"""));
    }

    [TestMethod]
    public void AccountPlan_UnknownWithoutProduct()
    {
        Assert.AreEqual(SpotifyPlan.Unknown, SpotifyAccountParser.ParsePlan("""{"id":"x"}"""));
        Assert.AreEqual(SpotifyPlan.Unknown, SpotifyAccountParser.ParsePlan("""{"error":{"status":429}}"""));
        Assert.AreEqual(SpotifyPlan.Unknown, SpotifyAccountParser.ParsePlan("not json"));
        Assert.AreEqual(SpotifyPlan.Unknown, SpotifyAccountParser.ParsePlan(null));
    }

    [TestMethod]
    public void BridgeMessage_ReadsPremiumRequired()
    {
        Assert.IsTrue(SpotifyBridgeMessage.TryParse("""{"type":"unavailable","message":"m","premiumRequired":true}""", out var message));
        Assert.AreEqual(SpotifyBridgeMessageKind.Unavailable, message.Kind);
        Assert.IsTrue(message.PremiumRequired);
    }
}
