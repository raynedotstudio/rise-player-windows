using System;
using System.Buffers.Text;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AppleMusicDeveloperTokenTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static string Token(string payload) => $"header.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload))}.signature";

    [TestMethod]
    [DataRow(8, false)]
    [DataRow(6, true)]
    [DataRow(-1, true)]
    public void ExpiresWithin_ComparesTheTokensExpiry(int daysLeft, bool expected)
    {
        var token = Token($"{{\"iss\":\"x\",\"exp\":{Now.AddDays(daysLeft).ToUnixTimeSeconds()}}}");
        Assert.AreEqual(expected, AppleMusicDeveloperToken.ExpiresWithin(token, TimeSpan.FromDays(7), Now));
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("not a token")]
    [DataRow("a.!!!.c")]
    [DataRow("a.bm90anNvbg.c")]
    public void ExpiresAt_IsNullForAnUnreadableToken(string? token) => Assert.IsNull(AppleMusicDeveloperToken.ExpiresAt(token));

    [TestMethod]
    public void ExpiresAt_IsNullWithoutAnExpiry()
    {
        Assert.IsNull(AppleMusicDeveloperToken.ExpiresAt(Token("{}")));
        Assert.IsNull(AppleMusicDeveloperToken.ExpiresAt(Token("[1]")));
        Assert.IsNull(AppleMusicDeveloperToken.ExpiresAt(Token("{\"exp\":99999999999999999}")));
    }
}
