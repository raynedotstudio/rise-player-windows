using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player.Services;
using Rise.Lyrics;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class LyricTimingTests
{
    private static LyricLine Line(long timeMs, string text, params (long TimeMs, string Text)[] words) =>
        new(timeMs, text, hasTimestamp: true, words.Select(word => new LyricWord(word.TimeMs, word.Text)).ToArray());

    [TestMethod]
    public void Build_ShowsTheIntroAndLongBreaksAsInterludes()
    {
        var rows = LyricTimeline.Build(new[] { Line(8_000, "One"), Line(12_000, "♪"), Line(30_000, "Two") });

        CollectionAssert.AreEqual(
            new[] { LyricRowKind.Interlude, LyricRowKind.Line, LyricRowKind.Interlude, LyricRowKind.Line },
            rows.Select(row => row.Kind).ToArray());
        Assert.AreEqual(0, rows[0].StartMs);
        Assert.AreEqual(8_000, rows[0].EndMs);
        Assert.AreEqual(30_000, rows[2].EndMs);
    }

    [TestMethod]
    public void Build_LeavesOutShortPausesAndClosingNotes()
    {
        var rows = LyricTimeline.Build(new[] { Line(1_000, "One"), Line(3_000, ""), Line(4_500, "Two"), Line(9_000, "...") });
        CollectionAssert.AreEqual(new[] { "One", "Two" }, rows.Select(row => row.Text).ToArray());
    }

    [TestMethod]
    public void Build_UntimedLyricsAreNeverCurrent()
    {
        var rows = LyricTimeline.Build(new[] { new LyricLine(0, "One", hasTimestamp: false), new LyricLine(0, "Two", hasTimestamp: false) });
        Assert.AreEqual(2, rows.Count);
        Assert.AreEqual(-1, LyricTimeline.ActiveIndex(rows, 5_000));
    }

    [TestMethod]
    public void Build_WordsEndWhenTheNextStartsOrTheyFadeOut()
    {
        var row = LyricTimeline.Build(new[] { Line(1_000, "Hello there", (1_000, "Hel"), (1_200, "lo "), (1_500, "there")), Line(60_000, "End") })[0];

        Assert.AreEqual(1_200, row.Words[0].EndMs);
        Assert.IsFalse(row.Words[0].EndsWord);
        Assert.IsTrue(row.Words[1].EndsWord);
        Assert.AreEqual("lo", row.Words[1].Text);
        Assert.IsTrue(row.Words[2].EndMs is > 1_500 and < 4_000);
        Assert.AreEqual(row.Words[2].EndMs, row.EndMs);
    }

    [TestMethod]
    public void Build_ReadsSpacesGivenAsWordsOfTheirOwn()
    {
        var words = LyricTimeline.Build(new[] { Line(0, "a b", (0, "a"), (100, " "), (200, "b")) })[0].Words;
        Assert.AreEqual(2, words.Count);
        Assert.IsTrue(words[0].EndsWord);
        Assert.AreEqual(200, words[0].EndMs);
    }

    [TestMethod]
    [DataRow(0, -1)]
    [DataRow(1_000, 0)]
    [DataRow(2_999, 0)]
    [DataRow(3_000, 1)]
    [DataRow(90_000, 1)]
    public void ActiveIndex_IsTheLastRowThatHasStarted(long position, int expected)
    {
        var rows = LyricTimeline.Build(new[] { Line(1_000, "One"), Line(3_000, "Two") });
        Assert.AreEqual(expected, LyricTimeline.ActiveIndex(rows, position));
    }

    [TestMethod]
    public void Clock_GlidesOverSmallDifferences()
    {
        var clock = new PlaybackClock();
        clock.Sample(1_000, isPlaying: true, now: 0);
        clock.Sample(1_450, isPlaying: true, now: 500);

        Assert.AreEqual(1_500, clock.PositionAt(500), 0.01);
        Assert.AreEqual(1_950, clock.PositionAt(1_000), 0.01);
        var last = 0d;
        for (var now = 500; now < 1_500; now += 10)
        {
            Assert.IsTrue(clock.PositionAt(now) > last);
            last = clock.PositionAt(now);
        }
    }

    [TestMethod]
    public void Clock_FollowsSeeksAndPausesAtOnce()
    {
        var clock = new PlaybackClock();
        clock.Sample(1_000, isPlaying: true, now: 0);
        clock.Sample(60_000, isPlaying: true, now: 500);
        Assert.AreEqual(60_000, clock.PositionAt(500), 0.01);

        clock.Sample(60_100, isPlaying: false, now: 600);
        Assert.AreEqual(60_100, clock.PositionAt(5_000), 0.01);
    }

    [TestMethod]
    public void Clock_AfterAJump_IgnoresTheOldPlace()
    {
        var clock = new PlaybackClock();
        clock.Sample(1_000, isPlaying: true, now: 0);
        clock.Jump(40_000, now: 100);
        clock.Sample(1_200, isPlaying: true, now: 200);
        Assert.AreEqual(40_100, clock.PositionAt(200), 0.01);

        // A seek the player did not make is given up on.
        clock.Sample(2_200, isPlaying: true, now: 1_200);
        Assert.AreEqual(2_200, clock.PositionAt(1_200), 0.01);
    }

    [TestMethod]
    public void Pulse_MovesAsMuchForAQuietSong()
    {
        static double Beat(double volume)
        {
            var pulse = new MusicPulse();
            var highest = 0d;
            for (var i = 0; i < 60; i++) highest = System.Math.Max(highest, pulse.Next(i % 10 < 3 ? volume : volume * 0.3, 33));
            return highest;
        }

        Assert.AreEqual(Beat(0.9), Beat(0.05), 0.01);
        Assert.IsTrue(Beat(0.9) > 0.8);
    }

    [TestMethod]
    public void Pulse_FallsAwayInSilence()
    {
        var pulse = new MusicPulse();
        pulse.Next(0.5, 200);
        for (var i = 0; i < 60; i++) pulse.Next(0, 33);
        Assert.IsTrue(pulse.Value < 0.01);
    }
}
