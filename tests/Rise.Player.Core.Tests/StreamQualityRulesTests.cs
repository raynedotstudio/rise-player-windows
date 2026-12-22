using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class StreamQualityRulesTests
{
    [TestMethod]
    [DataRow(1366, 768, 720)]
    [DataRow(1920, 1080, 1080)]
    [DataRow(1800, 1130, 1080)]
    [DataRow(2560, 1440, 1440)]
    [DataRow(3840, 2160, 2160)]
    [DataRow(1080, 1920, 720)]
    [DataRow(3440, 1440, 1440)]
    public void ScreenHeightLimit_IsTheFirstStepThatFillsTheScreen(int width, int height, int expected) =>
        Assert.AreEqual(expected, StreamQualityRules.ScreenHeightLimit(width, height));

    [TestMethod]
    public void FormatSelector_AutoFollowsTheScreen() =>
        Assert.AreEqual("bestvideo[height<=?1080]+bestaudio/best[height<=?1080]/best",
            StreamQualityRules.FormatSelector("auto", 1920, 1080));

    [TestMethod]
    public void FormatSelector_AutoLeavesTheChoiceToYtDlpWhenTheScreenIsUnknown() =>
        Assert.AreEqual("", StreamQualityRules.FormatSelector("auto", 0, 0));

    [TestMethod]
    public void FormatSelector_PresetsIgnoreTheScreen()
    {
        StringAssert.Contains(StreamQualityRules.FormatSelector("720", 3840, 2160), "height<=?720");
        Assert.AreEqual("bestaudio/best", StreamQualityRules.FormatSelector("audio", 3840, 2160));
    }
}
