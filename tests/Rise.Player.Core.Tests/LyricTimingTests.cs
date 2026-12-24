using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player.Services;
using Rise.Lyrics;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class LyricTimingTests
{
    private static LyricsState Timed(params long[] starts) =>
        new(LyricsSheet.Empty with { Rows = starts.Select(start => new LyricRow(LyricRowKind.Line, "La", start, start + 1_000, IsTimed: true, [])).ToArray() });

    [TestMethod]
    [DataRow(0, -1)]
    [DataRow(1_000, 0)]
    [DataRow(2_999, 0)]
    [DataRow(3_000, 1)]
    [DataRow(90_000, 1)]
    public void ActiveIndex_IsTheLastRowThatHasStarted(long position, int expected)
    {
        Assert.AreEqual(expected, Timed(1_000, 3_000).ActiveIndex(position));
    }

    [TestMethod]
    public void ActiveIndex_IsNoneForUntimedLyrics() =>
        Assert.AreEqual(-1, new LyricsState(LyricsSheet.Empty with { Rows = [new LyricRow(LyricRowKind.Line, "La", 0, 0, IsTimed: false, [])] }).ActiveIndex(5_000));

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
