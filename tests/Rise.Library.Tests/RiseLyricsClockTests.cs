using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.Library.Tests;

[TestClass]
public sealed class RiseLyricsClockTests
{
    [TestMethod]
    public void TheLineFollowsTheSong()
    {
        var clock = new RiseLyricsClock();
        clock.SetLines([1_000, 3_000]);
        Assert.AreEqual(-1, clock.Now(0).Line);

        clock.Sample(2_500, isPlaying: false);
        Assert.AreEqual(new RiseLyricsNow(2_500, 0, 0), clock.Now(0));
        Assert.AreEqual(1, clock.Now(600).Line);

        clock.SetLines([]);
        Assert.AreEqual(-1, clock.Now(600).Line);
        clock.Jump(-1);
        Assert.AreEqual(0, clock.Now(-100).PositionMs);
    }
}
