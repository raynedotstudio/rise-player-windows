using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class YouTubeMusicSearchTests
{
    [TestMethod]
    public void SearchUrl_EscapesQueryAndTargetsYouTubeMusic()
    {
        Assert.AreEqual(
            "https://music.youtube.com/search?q=Gilbert%20O%27Sullivan%20-%20Alone%20Again",
            YouTubeMusicSearch.SearchUrl("Gilbert O'Sullivan - Alone Again"));
    }

    [TestMethod]
    public void WatchUrl_TargetsYouTubeMusic()
    {
        Assert.AreEqual("https://music.youtube.com/watch?v=abcDEF12345", YouTubeMusicSearch.WatchUrl("abcDEF12345"));
    }

    [TestMethod]
    public void VideoWatchUrl_TargetsYouTubeItselfSoTheLinkPlaysAsVideo()
    {
        Assert.AreEqual("https://www.youtube.com/watch?v=abcDEF12345", YouTubeMusicSearch.VideoWatchUrl("abcDEF12345"));
    }
}
