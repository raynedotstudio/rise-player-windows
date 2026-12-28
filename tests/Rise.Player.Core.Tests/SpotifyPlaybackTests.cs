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
    }
}
