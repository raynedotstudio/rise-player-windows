using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class RiseVersionsTests
{
    [TestMethod]
    [DataRow("27.1.101.0", "27.1 Experimental 1", "Experimental")]
    [DataRow("27.1.201.0", "27.1 Preview 1", "Preview")]
    [DataRow("27.1.300", "27.1", "")]
    [DataRow("27.1.301", "27.1.1", "")]
    [DataRow("0.3.1", "0.3.1", "")]
    public void AVersionIsShownByItsMonthAndStage(string version, string shown, string stage)
    {
        Assert.AreEqual(shown, RiseVersions.Shown(version));
        Assert.AreEqual(stage, RiseVersions.Stage(version));
    }
}
