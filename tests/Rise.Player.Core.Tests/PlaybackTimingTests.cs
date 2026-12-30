using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class PlaybackTimingTests
{
    [TestMethod]
    [DataRow(0, "0:00")]
    [DataRow(65_000, "1:05")]
    [DataRow(3_599_000, "59:59")]
    [DataRow(3_600_000, "1:00:00")]
    [DataRow(3_723_000, "1:02:03")]
    [DataRow(-500, "0:00")]
    public void FormatTime_UsesMinutesUnderAnHour(long milliseconds, string expected) =>
        Assert.AreEqual(expected, PlaybackTiming.FormatTime(milliseconds));

    [TestMethod]
    public void ChapterItemTimeRange_FormatsStartAndEnd() =>
        Assert.AreEqual("1:02 - 3:45", new ChapterItem("X", 62_000, 225_000).TimeRange);

    [TestMethod]
    public void VideoFitsArea_MatchingAspect_ReturnsTrue() =>
        Assert.IsTrue(PlaybackTiming.VideoFitsArea(16.0 / 9.0, 1600, 900));

    [TestMethod]
    public void VideoFitsArea_MismatchedAspect_ReturnsFalse() =>
        Assert.IsFalse(PlaybackTiming.VideoFitsArea(16.0 / 9.0, 1000, 1000));

    [TestMethod]
    public void VideoFitsArea_UnknownAspectOrEmptyArea_ReturnsFalse()
    {
        Assert.IsFalse(PlaybackTiming.VideoFitsArea(0, 1600, 900));
        Assert.IsFalse(PlaybackTiming.VideoFitsArea(16.0 / 9.0, 0, 900));
    }
}
