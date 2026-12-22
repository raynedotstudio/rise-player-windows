using System;
using System.Collections.Generic;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// The ordered list of files to play, the current position and the shuffle order, owned by the
/// shared Rust core. Reads come from a cached snapshot that is refreshed after every change, so
/// the UI can read <see cref="Files"/>, <see cref="Index"/> and friends freely. Not thread-safe:
/// use it from the UI thread.
/// </summary>
public sealed class PlaybackQueue : IDisposable
{
    private readonly RiseQueue native;
    private QueueState state;

    /// <param name="random">Seeds the shuffle; pass a seeded instance for reproducible tests.</param>
    public PlaybackQueue(Random? random = null)
    {
        native = new RiseQueue((ulong)(random ?? Random.Shared).NextInt64());
        state = native.Snapshot();
    }

    public IReadOnlyList<string> Files => state.Files;
    public int Count => state.Files.Count;
    public bool HasMultiple => state.Files.Count > 1;
    public string Current => state.Files[state.Index];

    public int Index
    {
        get => state.Index;
        set => Update(() => native.SetIndex(value));
    }

    public int ShufflePosition
    {
        get => state.ShufflePosition;
        set => Update(() => native.SetShufflePosition(value));
    }

    public int ShuffleCount => state.ShuffleOrder.Count;

    public int ShuffledIndexAt(int position) => state.ShuffleOrder[position];

    /// <summary>The order tracks play in: the shuffle order when shuffling, otherwise list order.</summary>
    public IEnumerable<int> PlaybackOrder(bool shuffling) => native.PlaybackOrder(shuffling);

    /// <summary>Replaces the whole list. Returns false, changing nothing, when <paramref name="paths"/> is empty.</summary>
    public bool Replace(IReadOnlyList<string> paths, int index) => Update(() => native.Replace(paths, index));

    /// <summary>Inserts before <paramref name="at"/>; the current track stays current.</summary>
    public void Insert(int at, IReadOnlyList<string> paths) => Update(() => native.Insert(at, paths));

    public void Append(IReadOnlyList<string> paths) => Update(() => native.Append(paths));

    /// <summary>
    /// Removes a track, keeping <see cref="Index"/> on the same track or the one that replaces it.
    /// Returns true when the removed track was current, so the caller must open the new current track.
    /// </summary>
    public bool RemoveAt(int position) => Update(() => native.RemoveAt(position));

    /// <summary>Swaps two tracks; <see cref="Index"/> follows whichever was current.</summary>
    public void Swap(int a, int b) => Update(() => native.Swap(a, b));

    /// <summary>Moves a track, keeping <see cref="Index"/> on the same track. Out-of-range moves are ignored.</summary>
    public void Move(int from, int to)
    {
        if (from < 0 || to < 0 || from >= Count || to >= Count) return;
        Update(() => native.Move(from, to));
    }

    /// <summary>
    /// Makes <paramref name="order"/> (positions in <see cref="Files"/>, first to play first) the order tracks play in,
    /// and removes every track it leaves out. It must hold the current track, which stays current. While shuffling the
    /// list itself keeps its order, for when shuffle is turned off.
    /// </summary>
    public void Arrange(IReadOnlyList<int> order, bool shuffling) => Update(() => native.Arrange(order, shuffling));

    /// <summary>Makes a track current without disturbing the order: a shuffle carries on from where that track is in it.</summary>
    public void JumpTo(int index, bool shuffling)
    {
        Index = index;
        if (!shuffling) return;
        for (var i = 0; i < state.ShuffleOrder.Count; i++)
        {
            if (state.ShuffleOrder[i] != index) continue;
            ShufflePosition = i;
            return;
        }
    }

    public void Clear() => Update(native.Clear);

    public void ResetShuffle() => Update(native.ResetShuffle);

    /// <summary>Shuffles every track, starting with <paramref name="current"/> so it plays first.</summary>
    public void RebuildShuffle(int current) => Update(() => native.RebuildShuffle(current));

    /// <summary>
    /// Rebuilds the shuffle around the current track after the list changes. Returns false when
    /// a single track leaves nothing to shuffle, so the caller can turn shuffle off.
    /// </summary>
    public bool RefreshShuffleAfterChange(bool shuffling) => Update(() => native.RefreshShuffleAfterChange(shuffling));

    public bool CanStepPrevious(bool repeatAll, bool shuffling) => native.CanStep(repeatAll, shuffling).Previous;

    public bool CanStepNext(bool repeatAll, bool shuffling) => native.CanStep(repeatAll, shuffling).Next;

    /// <summary>Moves to the previous track, wrapping to the end. False when there is none.</summary>
    public bool StepPrevious(bool repeatAll, bool shuffling) => Update(() => native.StepPrevious(repeatAll, shuffling));

    /// <summary>Moves to the next track; at the end of a shuffle, repeat-all reshuffles. False when playback should stop.</summary>
    public bool StepNext(bool repeatAll, bool shuffling) => Update(() => native.StepNext(repeatAll, shuffling));

    /// <summary>The index <see cref="StepNext"/> would move to, or -1 when playback would stop.</summary>
    public int NextIndex(bool repeatAll, bool shuffling) => native.NextIndex(repeatAll, shuffling);

    /// <summary>What follows the current track when it finishes on its own.</summary>
    public TrackEndAction TrackEndAction(RepeatMode repeat, bool shuffling) => native.TrackEndAction((byte)repeat, shuffling);

    /// <summary>The track to preload for a gapless change, or -1 while the current track repeats or the next is unknown.</summary>
    public int PreloadIndex(RepeatMode repeat, bool shuffling) => native.PreloadIndex((byte)repeat, shuffling);

    public void Dispose() => native.Dispose();

    private void Update(Action change)
    {
        try { change(); }
        finally { state = native.Snapshot(state); }
    }

    private T Update<T>(Func<T> change)
    {
        try { return change(); }
        finally { state = native.Snapshot(state); }
    }
}
