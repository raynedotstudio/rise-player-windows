using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;
using Rise.Library.Native;

namespace Rise.Player.Core.Tests;

[TestClass]
public class PerformanceSettingsTests
{
    [TestMethod]
    public void EachChoiceHasItsPlan()
    {
        var aggressive = PerformanceSettings.For("Aggressive");
        Assert.AreEqual("Aggressive", aggressive.Name);
        Assert.AreEqual(TimeSpan.FromSeconds(6), aggressive.PageCloseDelay);
        Assert.IsFalse(aggressive.PlaysMotionArt);
        Assert.AreEqual(24_000_000, PerformanceSettings.For("Maximum").CoverPixelsKept);
        // One of the three, by the memory of this computer.
        Assert.AreNotEqual("Auto", PerformanceSettings.For("Auto").Name);
    }

    [TestMethod]
    public void AnEqualiserThatIsNotThereIsNotOpened()
    {
        if (RiseDesktop.HasEqualiser(AppContext.BaseDirectory)) return;
        Assert.ThrowsExactly<RiseCoreException>(() => RiseDesktop.OpenEqualiser(AppContext.BaseDirectory));
    }
}
