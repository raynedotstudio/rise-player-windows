using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class MusicVideoMatchScorerTests
{
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(205);

    private static YouTubeCandidate Hit(string id, string title, int seconds, string channel = "") =>
        new(id, title, TimeSpan.FromSeconds(seconds), channel);

    private static string? Pick(params YouTubeCandidate[] candidates) =>
        MusicVideoMatchScorer.PickBest(candidates, "Bad Guy", "Billie Eilish", Length);

    [TestMethod]
    public void SearchQuery_NamesArtistSongAndOfficialVideo()
    {
        Assert.AreEqual("Billie Eilish Bad Guy official video", MusicVideoMatchScorer.SearchQuery("Bad Guy", " Billie Eilish "));
    }

    [TestMethod]
    [DataRow("Bad Guy (feat. Justin Bieber) [Remastered]", "Billie Eilish Bad Guy official video")]
    [DataRow("(I Can't Get No) Satisfaction", "Billie Eilish Satisfaction official video")]
    [DataRow("(Untitled)", "Billie Eilish (Untitled) official video")]
    public void SearchQuery_DropsBracketedPartsOfTheTitle(string title, string expected)
    {
        Assert.AreEqual(expected, MusicVideoMatchScorer.SearchQuery(title, "Billie Eilish"));
    }

    [TestMethod]
    public void SearchQuery_WithoutAnArtistStartsWithTheSong()
    {
        Assert.AreEqual("Bad Guy official video", MusicVideoMatchScorer.SearchQuery("Bad Guy", ""));
    }

    [TestMethod]
    public void PickBest_PrefersTheOfficialUploadOnTheArtistsChannel()
    {
        var picked = Pick(
            Hit("reupload", "Billie Eilish - Bad Guy (Official Video)", 205, "Music Mix"),
            Hit("official", "Billie Eilish - bad guy (Official Music Video)", 206, "Billie Eilish"),
            Hit("lyrics", "Billie Eilish - Bad Guy (Lyrics)", 195, "Billie Eilish"));

        Assert.AreEqual("official", picked);
    }

    [TestMethod]
    [DataRow("BillieEilishVEVO")]
    [DataRow("Billie Eilish Official")]
    [DataRow("Official Billie Eilish")]
    public void PickBest_KnowsAnOfficialChannelByTheArtistsName(string channel)
    {
        // Nothing but the channel and the length says this is the video.
        Assert.AreEqual("video", Pick(Hit("video", "Bad Guy", 205, channel)));
    }

    [TestMethod]
    [DataRow("Billie Eilish - Bad Guy (Lyric Video)")]
    [DataRow("Billie Eilish - Bad Guy (Official Audio)")]
    [DataRow("Billie Eilish - Bad Guy (Live at Glastonbury) [Official Video]")]
    [DataRow("Billie Eilish - Bad Guy (Official Video) | REACTION")]
    [DataRow("Billie Eilish - Bad Guy (Official Video Teaser)")]
    [DataRow("Bad Guy - Billie Eilish (Cover) Official Video")]
    public void PickBest_RejectsOtherKindsOfUpload(string title)
    {
        Assert.IsNull(Pick(Hit("other", title, 205, "Billie Eilish")));
    }

    [TestMethod]
    public void PickBest_AllowsAWordTheVideosOwnTitleUses()
    {
        var picked = MusicVideoMatchScorer.PickBest(
            new[] { Hit("live", "Oasis - Live Forever (Official Video)", 278, "Oasis") }, "Live Forever", "Oasis", TimeSpan.FromSeconds(277));

        Assert.AreEqual("live", picked);
    }

    [TestMethod]
    public void PickBest_RejectsAnotherArtistsSongOfTheSameName()
    {
        Assert.IsNull(Pick(Hit("other", "Bad Guy (Official Video)", 205, "Some Band")));
    }

    [TestMethod]
    public void PickBest_RejectsAnotherSong()
    {
        Assert.IsNull(Pick(Hit("other", "Billie Eilish - Bury a Friend (Official Video)", 205, "Billie Eilish")));
    }

    [TestMethod]
    public void PickBest_AwayFromTheArtistsChannelNeedsTheWordingAndTheLength()
    {
        Assert.AreEqual("label", Pick(Hit("label", "Billie Eilish - Bad Guy (Official Video)", 210, "Interscope")));
        Assert.IsNull(Pick(Hit("plain", "Billie Eilish - Bad Guy", 205, "Music Mix")));
        Assert.IsNull(Pick(Hit("long", "Billie Eilish - Bad Guy (Official Video)", 290, "Music Mix")));
    }

    [TestMethod]
    public void PickBest_RejectsAClipOrALoopOfTheVideo()
    {
        Assert.IsNull(Pick(Hit("clip", "Billie Eilish - Bad Guy (Official Video)", 40, "Billie Eilish")));
        Assert.IsNull(Pick(Hit("loop", "Billie Eilish - Bad Guy (Official Video)", 3600, "Billie Eilish")));
    }

    [TestMethod]
    public void PickBest_WithoutAKnownLengthRestsOnChannelAndWording()
    {
        var picked = MusicVideoMatchScorer.PickBest(
            new[] { Hit("official", "Billie Eilish - Bad Guy (Official Video)", 0, "Billie Eilish") }, "Bad Guy", "Billie Eilish", TimeSpan.Zero);

        Assert.AreEqual("official", picked);
    }

    [TestMethod]
    public void PickBest_MatchesOneArtistOfAJointCreditAndIgnoresAccents()
    {
        var picked = MusicVideoMatchScorer.PickBest(
            new[] { Hit("video", "Beyonce - Deja Vu (Official Video) ft. Jay-Z", 245, "Beyoncé") },
            "Déjà Vu (feat. JAY-Z)", "Beyoncé & JAY-Z", TimeSpan.FromSeconds(240));

        Assert.AreEqual("video", picked);
    }

    [TestMethod]
    public void PickBest_KeepsTheSearchOrderAmongEquals()
    {
        var picked = Pick(
            Hit("first", "Billie Eilish - Bad Guy (Official Video)", 205, "Billie Eilish"),
            Hit("second", "Billie Eilish - Bad Guy (Official Video)", 205, "Billie Eilish"));

        Assert.AreEqual("first", picked);
    }

    [TestMethod]
    public void PickBest_WithNoHitsGivesNone()
    {
        Assert.IsNull(Pick());
    }
}
