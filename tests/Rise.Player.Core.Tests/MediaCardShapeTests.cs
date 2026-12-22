using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class MediaCardShapeTests
{
    [TestMethod]
    [DataRow(1.0, 100.0, DisplayName = "Cover")]
    [DataRow(1.04, 100.0, DisplayName = "Nearly square cover")]
    [DataRow(0.0, 100.0, DisplayName = "Unknown shape")]
    [DataRow(double.NaN, 100.0, DisplayName = "No shape")]
    [DataRow(1.5, 150.0, DisplayName = "Video")]
    [DataRow(4.0, 240.0, DisplayName = "Very wide video")]
    [DataRow(0.2, 56.25, DisplayName = "Very tall video")]
    public void Width_FollowsThePicture(double aspect, double expected) =>
        Assert.AreEqual(expected, MediaCardShape.Width(100, aspect, barWidth: 800), 0.01);

    [TestMethod]
    public void Width_LeavesRoomInANarrowBar()
    {
        Assert.AreEqual(144, MediaCardShape.Width(100, 1.78, barWidth: 400), 0.01);
        Assert.AreEqual(100, MediaCardShape.Width(100, 1.78, barWidth: 200), 0.01);
    }
}
