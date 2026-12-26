using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class SphericalViewTests
{
    [TestMethod]
    public void AViewIsTurnedWidenedAndGlidedByTheSharedCore()
    {
        var front = SphericalView.Front(SphereLayout.FullTopBottom);
        Assert.AreEqual(new SphericalView(0, 0, 90, SphereLayout.FullTopBottom), front);
        var target = front.Turned(-190, 10).Widened(-1000);
        Assert.AreEqual(new SphericalView(170, 10, 30, SphereLayout.FullTopBottom), target);
        Assert.IsTrue(front.Dragged(100, 0, 1000).Yaw < 0);
        Assert.AreEqual(target, front.Glided(target, 10));
        StringAssert.StartsWith(front.ToMpvShaderOptions(), "mpv360/fov=1.570796,mpv360/yaw=0.000000,");
    }

    [TestMethod]
    public void AFileSaysHowItIsLaidOut()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mkv");
        Assert.IsNull(SphericalView.LayoutOf(path));
        try
        {
            // A projection that is a cube.
            File.WriteAllBytes(path, [0x1A, 0x45, 0xDF, 0xA3, 0x76, 0x71, 0x81, 0x02]);
            Assert.AreEqual(SphereLayout.Cubemap, SphericalView.LayoutOf(path));
        }
        finally { File.Delete(path); }
    }
}
