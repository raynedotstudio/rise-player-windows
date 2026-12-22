using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AppleMusicPageParserTests
{
    private const string Artist = """
        {"data":[{"data":{"sections":[
          {"items":[{
            "circleArtwork":{"dictionary":{"bgColor":"111111","url":"https://img.example/photo/{w}x{h}{c}.{f}"}},
            "artistLogo":{"dictionary":{"url":"https://img.example/logo/{w}x{h}{c}.{f}"}},
            "videoArtwork":{"dictionary":{"motionDetailSquare":{"previewFrame":{"bgColor":"222222"},"video":"https://video.example/square.m3u8"}}},
            "wideVideoArtwork":{"dictionary":{"wide":{"previewFrame":{"bgColor":"0A0b0C","url":"https://img.example/frame.png"},"video":"https://video.example/wide.m3u8"}}},
            "colorBackdropArtwork":{"dictionary":{"bgColor":"333333"}},
            "bio":"First bio"}]},
          {"items":[{"bio":"Second bio"}]},
          {"header":{"item":{"titleLink":{"title":"Similar Artists"}}},
           "items":[{"title":"One"},{"titleLink":{"title":"Two"}},{"title":"One"},{"other":1}]}
        ]}}]}
        """;

    private static AppleMusicPage? Parse(string json) => AppleMusicPageParser.Parse(Encoding.UTF8.GetBytes(
        $"<html><script type=\"application/json\" id=\"serialized-server-data\">{json}</script><script>1</script></html>"));

    [TestMethod]
    public void Parse_ReadsEverythingAnArtistPageHas()
    {
        var page = Parse(Artist)!;

        Assert.AreEqual("https://img.example/photo/1050x1050cc.jpg", page.PhotoUrl(1050)!.AbsoluteUri);
        Assert.AreEqual("https://img.example/logo/1600x600bb.png", page.LogoUrl(1600, 600)!.AbsoluteUri);
        Assert.AreEqual("https://video.example/wide.m3u8", page.Video!.AbsoluteUri);
        Assert.AreEqual(0x0A0B0C, page.Background);
        Assert.AreEqual("First bio", page.Bio);
        CollectionAssert.AreEqual(new[] { "One", "Two" }, page.SimilarArtists.ToArray());
        Assert.IsTrue(page.HasHero);
    }

    [TestMethod]
    public void Parse_ReadsAnAlbumPage()
    {
        var page = Parse("""
            {"items":[{"modalPresentationDescriptor":{"paragraphText":"Notes"},
              "videoArtwork":{"video":"https://video.example/a.m3u8"},"wideVideoArtwork":null,"circleArtwork":null}]}
            """)!;

        Assert.AreEqual("Notes", page.AlbumNotes);
        Assert.AreEqual("https://video.example/a.m3u8", page.Video!.AbsoluteUri);
        Assert.IsNull(page.PhotoUrl(100));
        Assert.IsNull(page.Background);
    }

    [DataTestMethod]
    [DataRow("""{"videoArtwork":{"video":"http://video.example/a.m3u8"}}""")]
    [DataRow("""{"videoArtwork":{"video":"https://video.example/a.png"}}""")]
    [DataRow("""{"colorBackdropArtwork":{"bgColor":"nothex"}}""")]
    [DataRow("""{"colorBackdropArtwork":{"bgColor":12}}""")]
    [DataRow("{}")]
    public void Parse_IgnoresWhatItCannotUse(string json) => Assert.IsFalse(Parse(json)!.HasHero);

    [DataTestMethod]
    [DataRow("<html></html>")]
    [DataRow("<script id=\"serialized-server-data\">{\"a\":1}")]
    [DataRow("<script id=\"serialized-server-data\">not json</script>")]
    public void Parse_WithoutReadableData_GivesNothing(string html) =>
        Assert.IsNull(AppleMusicPageParser.Parse(Encoding.UTF8.GetBytes(html)));
}
