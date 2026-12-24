using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class WindowHoverRulesTests
{
    [TestMethod]
    public void IsInside_PointInsideBounds_IsTrue()
    {
        Assert.IsTrue(WindowHoverRules.IsInside(50, 50, 0, 0, 100, 100));
    }

    [TestMethod]
    public void IsInside_RightAndBottomEdgesAreExclusive()
    {
        Assert.IsFalse(WindowHoverRules.IsInside(100, 50, 0, 0, 100, 100));
        Assert.IsFalse(WindowHoverRules.IsInside(50, 100, 0, 0, 100, 100));
    }

    [TestMethod]
    public void IsInside_LeftAndTopEdgesAreInclusive()
    {
        Assert.IsTrue(WindowHoverRules.IsInside(0, 0, 0, 0, 100, 100));
    }
}
