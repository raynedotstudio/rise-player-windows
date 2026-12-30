using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class QueueEditsTests
{
    // Played: 3. Playing: 0. Up next: 4, 1, 2.
    private static readonly int[] Order = { 3, 0, 4, 1, 2 };

    [TestMethod]
    public void PlayNext_MovesTracksAfterTheCurrentOne()
    {
        CollectionAssert.AreEqual(new[] { 3, 0, 2, 4, 1 }, QueueEdits.PlayNext(Order, 0, new[] { 2 }));
        // A song already played comes back, and several keep the order they play in.
        CollectionAssert.AreEqual(new[] { 0, 3, 2, 4, 1 }, QueueEdits.PlayNext(Order, 0, new[] { 2, 3 }));
        CollectionAssert.AreEqual(Order, QueueEdits.PlayNext(Order, 0, new[] { 0 }));
    }

    [TestMethod]
    public void PlayLast_MovesTracksToTheEnd() =>
        CollectionAssert.AreEqual(new[] { 3, 0, 1, 2, 4 }, QueueEdits.PlayLast(Order, 0, new[] { 4 }));

    [TestMethod]
    public void MoveBefore_FollowsWhereTheTracksWereDropped()
    {
        CollectionAssert.AreEqual(new[] { 3, 0, 2, 4, 1 }, QueueEdits.MoveBefore(Order, 0, new[] { 2 }, 4));
        CollectionAssert.AreEqual(new[] { 3, 0, 1, 2, 4 }, QueueEdits.MoveBefore(Order, 0, new[] { 4 }, null));
        CollectionAssert.AreEqual(Order, QueueEdits.MoveBefore(Order, 0, new[] { 4 }, 4));
        CollectionAssert.AreEqual(Order, QueueEdits.MoveBefore(Order, 0, new[] { 2 }, 2));
    }

    [TestMethod]
    public void Nudge_StopsAtTheCurrentTrackAndTheEnds()
    {
        CollectionAssert.AreEqual(new[] { 3, 0, 1, 4, 2 }, QueueEdits.Nudge(Order, 0, 1, -1));
        CollectionAssert.AreEqual(Order, QueueEdits.Nudge(Order, 0, 4, -1));
        CollectionAssert.AreEqual(Order, QueueEdits.Nudge(Order, 0, 2, 1));
        CollectionAssert.AreEqual(Order, QueueEdits.Nudge(Order, 0, 0, 1));
    }

    [TestMethod]
    public void Removing_AlwaysKeepsTheCurrentTrack()
    {
        CollectionAssert.AreEqual(new[] { 0, 4, 2 }, QueueEdits.Remove(Order, 0, new[] { 0, 1, 3 }));
        CollectionAssert.AreEqual(new[] { 3, 0 }, QueueEdits.ClearUpNext(Order, 0));
        CollectionAssert.AreEqual(new[] { 0, 4, 1, 2 }, QueueEdits.ClearPlayed(Order, 0));
    }

    [TestMethod]
    public void RemoveDuplicates_KeepsTheCurrentCopyThenTheFirst()
    {
        var songs = new[] { "a", "b", "B", "a", "c" };
        CollectionAssert.AreEqual(new[] { 0, 4, 1 }, QueueEdits.RemoveDuplicates(Order, 0, i => new PlaylistSong(songs[i])));
    }

    [TestMethod]
    public void Reordering_TouchesOnlyWhatIsUpNext()
    {
        CollectionAssert.AreEqual(new[] { 3, 0, 1, 2, 4 }, QueueEdits.SortUpNext(Order, 0, i => $"Song {i}"));
        CollectionAssert.AreEqual(new[] { 3, 0, 4, 2, 1 }, QueueEdits.SortUpNext(Order, 0, i => TimeSpan.FromSeconds(9 - i)));
        CollectionAssert.AreEqual(new[] { 3, 0, 2, 1, 4 }, QueueEdits.ReverseUpNext(Order, 0));
        var mixed = QueueEdits.MixUpNext(Order, 0, new Random(1));
        CollectionAssert.AreEqual(new[] { 3, 0 }, mixed.Take(2).ToArray());
        CollectionAssert.AreEquivalent(Order, mixed);
    }

    [TestMethod]
    public void Arrange_KeepsTheCurrentTrackAndAShufflesList()
    {
        using var queue = new PlaybackQueue(new Random(7));
        queue.Replace(new[] { "a", "b", "c", "d" }, 1);

        queue.Arrange(new[] { 3, 1, 0 }, shuffling: true);

        CollectionAssert.AreEqual(new[] { "a", "b", "d" }, queue.Files.ToArray());
        Assert.AreEqual("b", queue.Current);
        CollectionAssert.AreEqual(new[] { 2, 1, 0 }, queue.PlaybackOrder(shuffling: true).ToArray());

        queue.Arrange(new[] { 2, 1 }, shuffling: false);
        CollectionAssert.AreEqual(new[] { "d", "b" }, queue.Files.ToArray());
        Assert.AreEqual(1, queue.Index);
    }

    [TestMethod]
    public void TakeFromSpotify_ReplacesWhatItWasTold()
    {
        static string Song(char letter) => $"spotify:track:{new string(letter, 22)}";
        using var queue = new PlaybackQueue(new Random(7));
        queue.Replace(new[] { "x.mp3", Song('a'), Song('b'), "y.mp3" }, 1);
        CollectionAssert.AreEqual(new[] { Song('b') }, queue.ForSpotify(Song('b'), shuffling: false));
        Assert.IsFalse(queue.TakeFromSpotify([Song('b')], shuffling: false));
        Assert.IsTrue(queue.TakeFromSpotify([Song('c')], shuffling: false));
        CollectionAssert.AreEqual(new[] { "x.mp3", Song('a'), Song('c'), "y.mp3" }, queue.Files.ToArray());
        Assert.AreEqual(2, queue.Find(Song('c').ToUpperInvariant()));
        Assert.IsNull(queue.Find("z.mp3"));
    }

    [TestMethod]
    public void JumpTo_CarriesOnTheShuffleFromThatTrack()
    {
        using var queue = new PlaybackQueue(new Random(7));
        queue.Replace(new[] { "a", "b", "c", "d" }, 0);
        queue.Arrange(new[] { 0, 2, 1, 3 }, shuffling: true);

        queue.JumpTo(1, shuffling: true);

        Assert.AreEqual("b", queue.Current);
        Assert.AreEqual(3, queue.NextIndex(repeatAll: false, shuffling: true));
        CollectionAssert.AreEqual(new[] { 0, 2, 1, 3 }, queue.PlaybackOrder(shuffling: true).ToArray());
    }
}
