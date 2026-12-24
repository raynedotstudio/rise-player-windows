using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class StreamQualityRulesTests
{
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
