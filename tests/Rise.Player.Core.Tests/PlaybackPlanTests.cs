using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class PlaybackPlanTests
{
    private const string Song = @"C:\Music\a.mp3";

    [TestMethod]
    public void Open_DecidesWhatHappens()
    {
        Assert.AreEqual(new Opening.Refuse(OpenRefusal.NothingGiven), PlaybackPlan.Open([], true, true));
        Assert.AreEqual(new Opening.Refuse(OpenRefusal.StreamingIsOff), PlaybackPlan.Open(["https://a.com/b.mp3"], false, true));
        Assert.AreEqual(new Opening.ReadDisc("E:"), PlaybackPlan.Open(["cdda://?device=E:"], true, true));
        const string album = "https://music.apple.com/us/album/a/1440857781";
        Assert.AreEqual(new Opening.LookUp(album), PlaybackPlan.Open([album], true, true));
        var play = (Opening.Play)PlaybackPlan.Open([Song], true, true);
        CollectionAssert.AreEqual(new[] { Song }, play.Paths);
        Assert.IsTrue(play.FillsFromFolder);
    }

    [TestMethod]
    public void Obstacle_SaysWhyASongCannotStart()
    {
        const string video = "https://www.youtube.com/watch?v=a";
        Assert.AreEqual(OpenRefusal.NeedsYtDlp, PlaybackPlan.Obstacle(video, true, false));
        Assert.IsNull(PlaybackPlan.Obstacle(video, true, true));
    }

    [TestMethod]
    public void FollowChapters_SaysWhereItIs()
    {
        ChapterItem[] chapters = [new("Opening", 0, 90_000, IsIntro: true), new("One", 90_000, 100_000)];
        var shown = PlaybackPlan.FollowChapters(chapters, 1_000, 1, default);
        Assert.AreEqual(new ChapterPlace(0, 0, 1_000, true), shown);
        Assert.AreEqual(new ChapterPlace(0, 0, 1_000, false), PlaybackPlan.FollowChapters(chapters, 9_000, 1, shown));
        Assert.AreEqual(1, PlaybackPlan.FollowChapters(chapters, 95_000, 1, shown).Current);
        CollectionAssert.AreEqual(new[] { 0.9 }, PlaybackPlan.ChapterMarks([0, 90_000], 100_000));
    }

    [TestMethod]
    public void Previous_RestartsOrStepsBack()
    {
        Assert.AreEqual(PreviousAction.Restart, PlaybackPlan.Previous(true, true, true, 3_001));
        Assert.AreEqual(PreviousAction.Step, PlaybackPlan.Previous(true, true, true, 3_000));
        Assert.AreEqual(PreviousAction.Nothing, PlaybackPlan.Previous(false, true, false, 0));
        Assert.AreEqual(1_000, PlaybackPlan.SeekTarget(5_000, 1_000));
    }

    [TestMethod]
    public void NextSpeed_StepsThroughTheSpeeds()
    {
        Assert.AreEqual(7, PlaybackPlan.Speeds.Length);
        Assert.AreEqual(1.25, PlaybackPlan.NextSpeed(1, faster: true));
        Assert.AreEqual(0.75, PlaybackPlan.NextSpeed(1, faster: false));
        Assert.IsNull(PlaybackPlan.NextSpeed(2, faster: true));
    }

    [TestMethod]
    public void ItemOf_TellsKindsApart()
    {
        Assert.AreEqual(new MediaItem(RiseMediaKind.File, Song, null, false), PlaybackPlan.ItemOf(Song));
        Assert.AreEqual(new MediaItem(RiseMediaKind.Disc, "dvd://", @"C:\a.iso", true), PlaybackPlan.ItemOf(@"C:\a.iso"));
        Assert.AreEqual(RiseMediaKind.AudioCd, PlaybackPlan.ItemOf("cdda://?device=E:&track=2").Kind);
        Assert.ThrowsExactly<RiseCoreException>(() => PlaybackPlan.ItemOf("cdda://?device=E:"));
    }

    [TestMethod]
    public void MpvOptions_FollowTheSettings()
    {
        var options = PlaybackPlan.MpvOptions(new MpvChoices { Quality = "audio", CookiesFrom = "edge", SpeedPercent = 125 });
        Assert.AreEqual("1.25", options["speed"]);
        Assert.AreEqual("bestaudio/best", options["ytdl-format"]);
        Assert.AreEqual(720, PlaybackPlan.LineLimit("720", 3840, 2160));
        Assert.AreEqual(1080, PlaybackPlan.LineLimit("auto", 1920, 1080));
        Assert.IsNull(PlaybackPlan.LineLimit("auto", 0, 0));
        StringAssert.EndsWith(options["ytdl-raw-options"], "cookies-from-browser=edge");
        Assert.IsFalse(options.ContainsKey("audio-device"));
    }

    [TestMethod]
    public void ChapterJump_StopsAtTheEnds()
    {
        double[] starts = [0, 10_000, 20_000];
        Assert.AreEqual(20_000, PlaybackPlan.ChapterJump(starts, 10_500, true));
        Assert.IsNull(PlaybackPlan.ChapterJump(starts, 20_000, true));
    }

    [TestMethod]
    public void Queue_ConductsWhatIsOpened()
    {
        const string apple = "applemusic://song/123";
        using var queue = new PlaybackQueue(new Random(1));
        Assert.ThrowsExactly<InvalidOperationException>(() => queue.Open(true, true, true));
        queue.Replace([apple, Song], 0);
        Assert.AreEqual(OpenRefusal.StreamingIsOff, queue.Open(false, true, true).Refusal);
        var start = queue.Open(true, true, true);
        Assert.AreEqual(new OpenStart(2, apple, null, PlaybackEngine.AppleMusic, PlaybackEngine.Player, OpenLookUp.Cover), start);
        Assert.AreEqual(2, queue.OpenNumber);
        Assert.AreEqual(AfterFailure.FindCopy, queue.Failed(2, isUnavailable: true));
        Assert.AreEqual(AfterFailure.Close, queue.Failed(2, isUnavailable: false));
        Assert.AreEqual(AfterFailure.Nothing, queue.Failed(1, isUnavailable: false));
        Assert.IsTrue(queue.PlayCopy(2, apple, @"C:\copy.mp3"));
        Assert.AreEqual(@"C:\copy.mp3", queue.Current);

        start = queue.Open(true, true, false);
        Assert.AreEqual(PlaybackEngine.AppleMusic, start.Leaves);
        Assert.IsNull(queue.Opened(2, RepeatMode.Off));
        Assert.AreEqual(new MissedSettings(false, true), queue.Opened(3, RepeatMode.One));
        queue.ResumeAt(5_000);
        var now = new PlaybackNow(true, true, 0, 60_000, IsReady: true);
        Assert.AreEqual(new PlaybackTick(5_000, true, true, true, true, true, true, true), queue.Tick(now));
        Assert.AreEqual(new PlaybackTick(null, true, false, false, true, false, false, false), queue.Tick(now));
        queue.LookAgain();
        Assert.IsTrue(queue.Tick(now).IsSlow);

        Assert.AreEqual(QueueMoved.ToOther, queue.Go(new(true, false, false)));
        Assert.AreEqual(Song, queue.Current);
        Assert.AreEqual(QueueMoved.Nowhere, queue.Go(new(true, false, false)));
        Assert.AreEqual(QueueMoved.ToStart, queue.Go(new(false, false, false, CanSeek: true, RestartsFirst: true, PositionMs: 9_000)));
    }

    [TestMethod]
    public void Queue_FollowsThePlayer()
    {
        using var queue = new PlaybackQueue(new Random(1));
        queue.Replace([@"E:\b.mp3"], 0);
        Assert.IsTrue(queue.FillFromFolder(@"E:\b.mp3", [Song, @"E:\b.mp3", @"C:\c.mp3"], false));
        Assert.AreEqual(1, queue.Index);
        Assert.AreEqual(new QueueUpcoming(@"C:\c.mp3", Song, null), queue.Upcoming(RepeatMode.Off, false, false));
        Assert.IsNull(queue.Upcoming(RepeatMode.Off, false, stopsAfter: true).Next);
        Assert.AreEqual(AfterEnd.Next, queue.Ended(PlaybackEngine.Player, RepeatMode.Off, false, false));
        Assert.AreEqual(AfterEnd.Stop, queue.Ended(PlaybackEngine.Player, RepeatMode.Off, false, stopsAfter: true));
        Assert.AreEqual(AfterEnd.Nothing, queue.Ended(PlaybackEngine.Spotify, RepeatMode.Off, false, false));
        Assert.AreEqual(QueueRemoval.Everything, queue.DropUnder(@"E:\"));
        Assert.IsFalse(queue.WentOnTo(Song, false, false));
        Assert.IsTrue(queue.WentOnTo(@"C:\c.mp3", false, false));
        Assert.AreEqual(QueueRemoval.Removed, queue.DropUnder(@"E:\"));
        Assert.AreEqual(@"C:\c.mp3", queue.Current);
        Assert.AreEqual(2, queue.Count);
    }
}
