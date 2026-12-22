using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class AppleMusicBrowseParserTests
{
    private static readonly AppleMusicShelfTitles Titles = new("Featured", "Live radio", "Radio episodes");

    private static System.Collections.Generic.IReadOnlyList<StreamingHomeSection> Parse(string sections) =>
        AppleMusicBrowseParser.Parse(Encoding.UTF8.GetBytes(
            "<html><script type=\"application/json\" id=\"serialized-server-data\">{\"data\":[{\"data\":{\"sections\":[" + sections + "]}}]}</script></html>"), Titles);

    private static string Item(string kind, string id, string title, string extra = "") => """
        {"contentDescriptor":{"kind":"KIND","identifiers":{"storeAdamID":"ID"},"url":"https://music.apple.com/gb/KIND/ID"},
         "title":"TITLE","artwork":{"dictionary":{"url":"https://a.example/{w}x{h}{c}.{f}"}}EXTRA}
        """.Replace("KIND", kind).Replace("\"ID\"", $"\"{id}\"").Replace("/ID\"", $"/{id}\"").Replace("TITLE", title).Replace("EXTRA", extra);

    private static string Shelf(string itemKind, string title, params string[] items) => """
        {"itemKind":"KIND","header":{"item":{"titleLink":{"title":"TITLE"}}},"items":[ITEMS]}
        """.Replace("KIND", itemKind).Replace("TITLE", title).Replace("ITEMS", string.Join(",", items));

    [TestMethod]
    public void Parse_ReadsShelvesInOrder()
    {
        var sections = Parse(string.Join(",",
            Shelf("flowcaseLockup", "", Item("playlist", "pl.1", "Hits")),
            Shelf("trackLockup", "Best New Songs", Item("song", "12", "Song", ""","artistName":"Artist","duration":123000,"tertiaryLinks":[{"title":"Album"}]""")),
            Shelf("verticalVideoLockup", "Videos", Item("musicVideo", "13", "Video", ""","subtitleLinks":[{"title":"One"},{"title":"Two"}]"""))));

        CollectionAssert.AreEqual(new[] { "Featured", "Best New Songs", "Videos" }, sections.Select(section => section.Title).ToArray());
        Assert.AreEqual(StreamingCardSize.Large, sections[0].CardSize);
        Assert.AreEqual("https://a.example/600x600cc.jpg", sections[0].Items[0].ArtworkUrl);

        var song = sections[1].Items[0];
        Assert.AreEqual(StreamingSectionLayout.TrackList, sections[1].Layout);
        Assert.AreEqual("Artist", song.Subtitle);
        Assert.AreEqual("Album", song.Album);
        Assert.AreEqual(123, song.Duration.TotalSeconds);
        Assert.AreEqual("12", song.ToTrack().AppleMusicId);

        Assert.AreEqual("One, Two", sections[2].Items[0].Subtitle);
        Assert.AreEqual("https://a.example/640x360cc.jpg", sections[2].Items[0].ArtworkUrl);
    }

    [TestMethod]
    public void Parse_LeavesOutWhatCannotBeOpened()
    {
        var sections = Parse(string.Join(",",
            Shelf("linkComponentModel", "More to Explore", """{"title":"Concerts"}"""),
            Shelf("squareLockup", "Mixed", Item("appleCurator", "9", "Curator"), Item("album", "10", "Album"), Item("album", "10", "Album"))));

        Assert.AreEqual(1, sections.Count);
        Assert.AreEqual("Album", sections[0].Items.Single().Title);
    }

    [TestMethod]
    public void Parse_RenamesShelvesMeantForNonSubscribers()
    {
        var sections = Parse(string.Join(",",
            Shelf("liveRadioGridLockup", "Listen to Live Radio for Free", Item("radioStation", "ra.1", "Apple Music 1")),
            Shelf("horizontalLockup", "Subscribe to Play Episodes", Item("radioStation", "ra.2", "Episode"))));

        CollectionAssert.AreEqual(new[] { "Live radio", "Radio episodes" }, sections.Select(section => section.Title).ToArray());
        Assert.AreEqual(StreamingItemKind.Station, sections[0].Items[0].Kind);
    }

    [TestMethod]
    public void Parse_PageWithoutData_IsEmpty() =>
        Assert.AreEqual(0, AppleMusicBrowseParser.Parse(Encoding.UTF8.GetBytes("<html></html>"), Titles).Count);
}
