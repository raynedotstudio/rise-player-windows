using System;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class IdleReleaseTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(30);
    private static readonly TimeSpan LongEnough = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Never = TimeSpan.FromMilliseconds(200);

    [TestMethod]
    public void ReleasesOnceUnused()
    {
        using var released = new ManualResetEventSlim();
        using var idle = new IdleRelease(Soon, released.Set);
        idle.Use().Dispose();
        Assert.IsTrue(released.Wait(LongEnough));
    }

    [TestMethod]
    public void WaitsForEveryUseToEnd()
    {
        using var released = new ManualResetEventSlim();
        using var idle = new IdleRelease(Soon, released.Set);
        using var kept = idle.Use();
        var ended = idle.Use();
        ended.Dispose();
        ended.Dispose();
        idle.Restart();
        Assert.IsFalse(released.Wait(Never));
        kept.Dispose();
        Assert.IsTrue(released.Wait(LongEnough));
    }

    [TestMethod]
    public void DoesNotReleaseWhatIsInUse()
    {
        using var idle = new IdleRelease(LongEnough, () => { });
        var use = idle.Use();
        Assert.IsFalse(idle.TryRelease(Assert.Fail));
        use.Dispose();
        var released = false;
        Assert.IsTrue(idle.TryRelease(() => released = true));
        Assert.IsTrue(released);
    }

    [TestMethod]
    public void DoesNothingOnceDisposed()
    {
        var idle = new IdleRelease(LongEnough, () => { });
        idle.Dispose();
        idle.Use().Dispose();
        idle.Restart();
        Assert.IsFalse(idle.TryRelease(Assert.Fail));
    }
}
