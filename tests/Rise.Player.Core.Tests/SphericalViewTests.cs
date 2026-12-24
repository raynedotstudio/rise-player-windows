using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class SphericalViewTests
{
    [TestMethod]
    public void AViewIsDraggedAndWidened()
    {
        var view = SphericalView.Default.Dragged(100, 50, 1000, 500).Widened(-1000);
        Assert.AreEqual(new SphericalView(-9, 9, 30), view);
    }

    [TestMethod]
    public void ShaderOptionsUseRadians() =>
        StringAssert.StartsWith(SphericalView.Default.ToMpvShaderOptions(), "mpv360/fov=1.570796,mpv360/yaw=0.000000,");
}
