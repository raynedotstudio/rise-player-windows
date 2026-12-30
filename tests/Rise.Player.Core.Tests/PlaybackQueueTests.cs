using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class PlaybackQueueTests
{
    private static string[] Paths(int count) => Enumerable.Range(0, count).Select(i => $"track{i}.mp3").ToArray();

    [TestMethod]
    public void Replace_WithNoPaths_ReturnsFalseAndKeepsQueue()
    {
        var queue = new PlaybackQueue();
        queue.Replace(Paths(3), 1);

        Assert.IsFalse(queue.Replace(Array.Empty<string>(), 0));
        Assert.AreEqual(3, queue.Count);
    }

    [TestMethod]
    public void Replace_ClampsIndexIntoRange()
    {
        var queue = new PlaybackQueue();

        queue.Replace(Paths(3), 99);

        Assert.AreEqual(2, queue.Index);
        Assert.AreEqual("track2.mp3", queue.Current);
    }

    [TestMethod]
    public void HasMultiple_IsFalseForSingleTrack()
    {
        var queue = new PlaybackQueue();
        queue.Replace(Paths(1), 0);

        Assert.IsFalse(queue.HasMultiple);
    }

    [TestMethod]
    public void RebuildShuffle_PutsCurrentTrackFirstAndIncludesEveryTrackOnce()
    {
        var queue = new PlaybackQueue(new Random(7));
        queue.Replace(Paths(6), 2);

        queue.RebuildShuffle(2);

        Assert.AreEqual(6, queue.ShuffleCount);
        Assert.AreEqual(2, queue.ShuffledIndexAt(0));
        CollectionAssert.AreEquivalent(Enumerable.Range(0, 6).ToList(), Enumerable.Range(0, 6).Select(queue.ShuffledIndexAt).ToList());
    }

    [TestMethod]
    public void RebuildShuffle_WithEmptyQueue_LeavesNoShuffleOrder()
    {
        var queue = new PlaybackQueue(new Random(7));

        queue.RebuildShuffle(0);

        Assert.AreEqual(0, queue.ShuffleCount);
    }

    [TestMethod]
    public void PlaybackOrder_UsesListOrderWhenNotShuffling()
    {
        var queue = new PlaybackQueue(new Random(7));
        queue.Replace(Paths(3), 0);
        queue.RebuildShuffle(0);

        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, queue.PlaybackOrder(shuffling: false).ToArray());
    }

    [TestMethod]
    public void PlaybackOrder_FallsBackToListOrderWhenShuffleIsStale()
    {
        var queue = new PlaybackQueue(new Random(7));
        queue.Replace(Paths(3), 0);
        queue.RebuildShuffle(0);
        queue.Append(Paths(1));

        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, queue.PlaybackOrder(shuffling: true).ToArray());
    }

    [TestMethod]
    public void Swap_ExchangesTwoTracks()
    {
        var queue = new PlaybackQueue();
        queue.Replace(Paths(3), 0);

        queue.Swap(0, 2);

        CollectionAssert.AreEqual(new[] { "track2.mp3", "track1.mp3", "track0.mp3" }, queue.Files.ToArray());
    }

    [TestMethod]
    public void Clear_EmptiesQueueResetsIndexAndShuffle()
    {
        var queue = new PlaybackQueue(new Random(7));
        queue.Replace(Paths(3), 2);
        queue.RebuildShuffle(2);

        queue.Clear();

        Assert.AreEqual(0, queue.Count);
        Assert.AreEqual(0, queue.Index);
        Assert.AreEqual(0, queue.ShuffleCount);
    }

    [TestMethod]
    public void Gather_FillsTheQueueInTheListsOrder()
    {
        using var queue = new PlaybackQueue(new Random(1));
        queue.BeginGathering("b", 1, 4);
        Assert.AreEqual("b", queue.Current);
        CollectionAssert.AreEqual(new[] { 2, 3, 0 }, queue.NextToGather());
        Assert.AreEqual(0, queue.NextToGather().Length);
        Assert.AreEqual(QueueGathered.Appended, queue.Gather(2, "c", shuffling: false));
        Assert.AreEqual(QueueGathered.Nothing, queue.Gather(3, null, shuffling: false));
        queue.ReplaceSong("b", "b2");
        Assert.AreEqual(QueueGathered.Inserted, queue.Gather(0, "a", shuffling: false));
        CollectionAssert.AreEqual(new[] { "a", "b2", "c" }, queue.Files.ToArray());
        Assert.AreEqual("b2", queue.Current);
        queue.Append(new[] { "else" });
        Assert.AreEqual(QueueGathered.Over, queue.Gather(3, "d", shuffling: false));
    }

    [TestMethod]
    public void Sent_GoesOnToASongOfTheQueueOrOpensIt()
    {
        using var queue = new PlaybackQueue();
        queue.Replace(new[] { "spotify:track:1111111111111111111111", "spotify:track:2222222222222222222222" }, 0);
        var second = new SentPath("spotify:track:2222222222222222222222", IsElsewhere: true);
        Assert.AreEqual(new AfterSent(SentAction.Nothing), queue.Sent(second, isBusy: true, hasMedia: true, shuffling: false));
        Assert.AreEqual(second, queue.SentWhileBusy());
        Assert.IsNull(queue.SentWhileBusy());

        Assert.AreEqual(new AfterSent(SentAction.OpenCurrent, Forward: true), queue.Sent(second, isBusy: false, hasMedia: true, shuffling: false));
        Assert.AreEqual(1, queue.Index);
        var after = queue.Sent(new("spotify:track:9999999999999999999999", IsElsewhere: true), isBusy: false, hasMedia: true, shuffling: false);
        Assert.AreEqual(SentAction.OpenAlone, after.Do);
        Assert.IsTrue(queue.IsFollowing);
        Assert.IsTrue(queue.EndFollowing(after.Turn));
        Assert.IsFalse(queue.IsFollowing);
    }

    [TestMethod]
    public void Extending_IsOnlyAtTheEndAndForTheSameQueue()
    {
        using var queue = new PlaybackQueue(new Random(1));
        bool Begins(RepeatMode repeat = RepeatMode.Off) => queue.BeginExtending(repeat, shuffling: false, isVideo: false);
        Assert.IsFalse(Begins());
        queue.Replace(new[] { "a", "b" }, 0);
        Assert.IsFalse(Begins());
        queue.Index = 1;
        Assert.IsFalse(Begins(RepeatMode.All));
        var number = queue.BeginLoading();
        Assert.IsFalse(Begins());
        Assert.AreEqual(new LoadingEnd(IsNewest: true, EndsBusy: true), queue.EndLoading(number));
        Assert.IsTrue(Begins());
        Assert.IsFalse(Begins());
        Assert.IsTrue(queue.EndExtending());
        Assert.IsTrue(Begins());
        queue.Append(new[] { "c" });
        Assert.IsFalse(queue.EndExtending());
        queue.BeginLoading();
        queue.StopLoading();
    }
}
