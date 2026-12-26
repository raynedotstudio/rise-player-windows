using System.Collections.Generic;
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
    public void ChapterAt_ReturnsLastChapterStartedBeforePosition()
    {
        var chapters = new List<ChapterItem> { new("A", 0, 10_000), new("B", 10_000, 20_000), new("C", 20_000, 30_000) };

        Assert.AreEqual("B", PlaybackTiming.ChapterAt(chapters, 15_000)?.Title);
        Assert.AreEqual("C", PlaybackTiming.ChapterAt(chapters, 20_000)?.Title);
    }

    [TestMethod]
    public void ChapterAt_ReturnsNullWhenNoChapterStartedYet()
    {
        var chapters = new List<ChapterItem> { new("A", 5_000, 10_000) };

        Assert.IsNull(PlaybackTiming.ChapterAt(chapters, 1_000));
    }

    [TestMethod]
    public void IntroAt_ReturnsChapterWhileInsideIntro()
    {
        var intro = new ChapterItem("Opening", 0, 90_000, IsIntro: true);

        Assert.AreSame(intro, PlaybackTiming.IntroAt(intro, 30_000));
    }

    [TestMethod]
    public void IntroAt_ReturnsNullAfterIntroEnds()
    {
        var intro = new ChapterItem("Intro", 0, 90_000, IsIntro: true);

        Assert.IsNull(PlaybackTiming.IntroAt(intro, 90_000));
    }

    [TestMethod]
    public void IntroAt_IgnoresNonIntroChapters()
    {
        var chapter = new ChapterItem("Verse", 0, 90_000);

        Assert.IsNull(PlaybackTiming.IntroAt(chapter, 30_000));
    }

    [TestMethod]
    [DataRow(1_000, 8_900, 1, true)]
    [DataRow(1_000, 9_000, 1, false)]
    // The same time on the clock at double speed.
    [DataRow(0, 15_000, 2, true)]
    public void OffersSkip_EndsAfterAWhile(double from, double position, double speed, bool expected) =>
        Assert.AreEqual(expected, PlaybackTiming.OffersSkip(from, position, speed));

    [TestMethod]
    public void ChapterFractions_DropStartsAtOrOutsideTheMedia()
    {
        var chapters = new List<ChapterItem> { new("A", 0), new("B", 25_000), new("C", 100_000) };

        CollectionAssert.AreEqual(new[] { 0.25 }, PlaybackTiming.ChapterFractions(chapters, 100_000));
    }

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
