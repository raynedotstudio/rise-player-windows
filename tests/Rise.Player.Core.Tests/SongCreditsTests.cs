using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Lyrics;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class SongCreditsTests
{
    private const string Search = """
        {"recordings":[
          {"id":"mix","score":100,"title":"Rockabye","length":104000,"disambiguation":"part of a DJ-mix","releases":[{"title":"Grandmix"}]},
          {"id":"other","score":94,"title":"Rockabye Baby","length":248000,"releases":[{"title":"x"}]},
          {"id":"radio","score":75,"title":"Rockabye (feat. Sean Paul & Anne-Marie) [Radio Edit]","length":192776,"releases":[{"title":"x"}]},
          {"id":"song","score":74,"title":"Rockabye","length":252000,"releases":[{"title":"What Is Love?"},{"title":"Hits"},{"title":"More"}]}
        ]}
        """;

    private const string Recording = """
        {"artist-credit":[{"name":"Clean Bandit","joinphrase":" & "},{"name":"Anne‐Marie"}],
         "relations":[
          {"type":"producer","attributes":[],"target-credit":"","artist":{"name":"Steve Mac"}},
          {"type":"mix","attributes":[],"artist":{"name":"Phil Tan"}},
          {"type":"instrument","attributes":["piano (grand)","guest"],"artist":{"name":"Steve Mac"}},
          {"type":"vocal","attributes":["lead vocals"],"artist":{"name":"Anne-Marie"}},
          {"type":"phonographic copyright","attributes":[],"label":{"name":"A label"}},
          {"type":"performance","work":{"title":"Rockabye","relations":[
            {"type":"writer","attributes":[],"artist":{"name":"Ina Wroldsen"}},
            {"type":"writer","attributes":[],"artist":{"name":"Steve Mac"}},
            {"type":"composer","attributes":[],"target-credit":"S. Mac","artist":{"name":"Steve Mac"}}]}}]}
        """;

    [TestMethod]
    public void PickRecordings_PrefersTheSongOverOtherVersions()
    {
        var ids = MusicBrainzCredits.PickRecordings(Search, new("Rockabye", "Clean Bandit", "What Is Love?", 251));

        Assert.AreEqual("song", ids[0]);
        Assert.AreEqual("mix", ids[^1]);
        CollectionAssert.DoesNotContain(ids.ToArray(), "other");
        Assert.AreEqual(0, MusicBrainzCredits.PickRecordings("""{"error":"busy"}""", new("a", "b", "", 0)).Count);
    }

    [TestMethod]
    public void ReadRecording_GroupsPeopleByWhatTheyDid()
    {
        var credits = MusicBrainzCredits.ReadRecording(Recording);

        var performers = credits.In(CreditSection.Performers);
        CollectionAssert.AreEqual(new[] { "Clean Bandit", "Anne‐Marie", "Steve Mac" }, performers.Select(p => p.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "Performer", "Vocals" }, performers[1].Roles.ToArray());
        CollectionAssert.AreEqual(new[] { "Piano" }, performers[2].Roles.ToArray());
        CollectionAssert.AreEqual(new[] { "Ina Wroldsen", "Steve Mac", "S. Mac" }, credits.In(CreditSection.Writers).Select(p => p.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "Mixing" }, credits.In(CreditSection.Production)[1].Roles.ToArray());
        Assert.IsTrue(credits.FromMusicBrainz);
    }

    [TestMethod]
    public void In_LeavesOutANameThatOnlyJoinsOthers()
    {
        static CreditEntry Performer(string name) => new(CreditSection.Performers, name, "Performer");
        var together = new SongCredits([Performer("Clean Bandit, Sean Paul & Anne-Marie"), Performer("Simon & Garfunkel")], fromMusicBrainz: false);

        Assert.AreEqual(2, together.In(CreditSection.Performers).Count);
        CollectionAssert.AreEqual(new[] { "Simon & Garfunkel", "Clean Bandit", "Sean Paul", "Anne‐Marie" },
            together.With(new([Performer("Clean Bandit"), Performer("Sean Paul"), Performer("Anne‐Marie")], fromMusicBrainz: true))
                .In(CreditSection.Performers).Select(p => p.Name).ToArray());
    }

    [TestMethod]
    public void With_MergesTheSamePersonFromTwoSources()
    {
        var file = new SongCredits(new[] { new CreditEntry(CreditSection.Writers, "Beyoncé", "Composer") }, fromMusicBrainz: false);
        var online = new SongCredits(new[] { new CreditEntry(CreditSection.Writers, "BEYONCE", "Lyricist"), new CreditEntry(CreditSection.Writers, "Beyoncé", "Composer") }, fromMusicBrainz: true);

        var writer = file.With(online).In(CreditSection.Writers).Single();

        Assert.AreEqual("Beyoncé", writer.Name);
        CollectionAssert.AreEqual(new[] { "Composer", "Lyricist" }, writer.Roles.ToArray());
        Assert.IsFalse(file.With(SongCredits.None).FromMusicBrainz);
    }

    [TestMethod]
    public void SearchText_AsksForTheLeadArtistAndThePlainTitle()
    {
        Assert.AreEqual("recording:\"Rockabye\" AND artist:\"Clean Bandit\"",
            MusicBrainzCredits.SearchText(new("Rockabye (feat. Sean Paul)", "Clean Bandit, Sean Paul & Anne-Marie", "", 0)));
        Assert.AreEqual("recording:\"Say \\\"Hi\\\"\" AND artist:\"Tyler, The Creator\"",
            MusicBrainzCredits.SearchText(new("Say \"Hi\"", "Tyler, The Creator", "", 0)));
    }
}
