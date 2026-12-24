using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AppleMusicLinkParserTests
{
    [TestMethod]
    [DataRow("https://music.apple.com/us/album/alone-again/1499378108?i=1499378115", true)]
    [DataRow("https://MUSIC.APPLE.COM/us/album/x/1499378108", true)]
    [DataRow("https://music.apple.com.evil.example/us/album/x/1", false)]
    [DataRow("https://open.spotify.com/track/abc", false)]
    [DataRow("not a url", false)]
    public void IsAppleMusicUrl_MatchesOnlyAppleMusicHost(string url, bool expected)
    {
        Assert.AreEqual(expected, AppleMusicLinkParser.IsAppleMusicUrl(url));
    }
}
