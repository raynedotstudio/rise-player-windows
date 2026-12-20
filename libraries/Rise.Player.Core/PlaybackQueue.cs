using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.App.Player;

// The ordered list of files to play, the current position and the shuffle order. Holds no UI or playback state.
public sealed class PlaybackQueue
{
    private readonly List<string> files = new();
    private readonly List<int> shuffleOrder = new();
    private readonly Random random;
    private int shufflePosition;

    public PlaybackQueue(Random? random = null) => this.random = random ?? Random.Shared;

    public IReadOnlyList<string> Files => files;
    public int Count => files.Count;
    public int Index { get; set; }
    public string Current => files[Index];
    public bool HasMultiple => files.Count > 1;

    public int ShufflePosition
    {
        get => shufflePosition;
        set => shufflePosition = value;
    }

    public int ShuffleCount => shuffleOrder.Count;

    public int ShuffledIndexAt(int position) => shuffleOrder[position];

    // The order in which tracks play: the shuffle order when shuffling and it matches the list, otherwise list order.
    public IEnumerable<int> PlaybackOrder(bool shuffling) =>
        shuffling && shuffleOrder.Count == files.Count ? shuffleOrder : Enumerable.Range(0, files.Count);

    // Replaces the whole list. Returns false when there is nothing to replace it with.
    public bool Replace(IReadOnlyList<string> paths, int index)
    {
        if (paths.Count == 0) return false;
        files.Clear();
        files.AddRange(paths);
        Index = Math.Clamp(index, 0, files.Count - 1);
        return true;
    }

    public void Insert(int at, IReadOnlyList<string> paths) => files.InsertRange(at, paths);

    public void Append(IReadOnlyList<string> paths) => files.AddRange(paths);

    // Removes a track and keeps Index on the same track, or on the track that replaces it.
    // Returns true when the removed track was the current one, so the caller must open the new current track.
    public bool RemoveAt(int position)
    {
        files.RemoveAt(position);
        if (position < Index)
        {
            Index--;
            return false;
        }
        if (position == Index)
        {
            if (Index >= files.Count) Index = files.Count - 1;
            return true;
        }
        return false;
    }

    // Swaps two tracks and moves Index with whichever of them was current.
    public void Swap(int a, int b)
    {
        (files[a], files[b]) = (files[b], files[a]);
        if (Index == a) Index = b;
        else if (Index == b) Index = a;
    }

    // Moves a track from one position to another, keeping Index on the same track.
    public void Move(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= files.Count || to >= files.Count) return;
        var item = files[from];
        files.RemoveAt(from);
        files.Insert(to, item);
        if (Index == from) Index = to;
        else if (from < Index && to >= Index) Index--;
        else if (from > Index && to <= Index) Index++;
    }

    public void Clear()
    {
        files.Clear();
        Index = 0;
        ResetShuffle();
    }

    public void ResetShuffle()
    {
        shuffleOrder.Clear();
        shufflePosition = 0;
    }

    // Moves to the previous track, wrapping to the end. Returns false when the queue has no other track.
    public bool StepPrevious(bool repeatAll, bool shuffling)
    {
        if (!CanStepPrevious(repeatAll, shuffling)) return false;
        if (shuffling && HasMultiple)
        {
            shufflePosition = shufflePosition > 0 ? shufflePosition - 1 : shuffleOrder.Count - 1;
            Index = shuffleOrder[shufflePosition];
        }
        else
        {
            Index = Index > 0 ? Index - 1 : files.Count - 1;
        }
        return true;
    }

    // Moves to the next track. At the end of a shuffle, repeat-all reshuffles and restarts it. Returns false when playback should stop.
    public bool StepNext(bool repeatAll, bool shuffling)
    {
        if (!CanStepNext(repeatAll, shuffling)) return false;
        if (shuffling && HasMultiple)
        {
            if (shufflePosition + 1 < shuffleOrder.Count)
            {
                shufflePosition++;
                Index = shuffleOrder[shufflePosition];
            }
            else
            {
                RebuildShuffle(random.Next(files.Count));
                Index = shuffleOrder[0];
            }
        }
        else
        {
            Index = Index + 1 < files.Count ? Index + 1 : 0;
        }
        return true;
    }

    public bool CanStepPrevious(bool repeatAll, bool shuffling) =>
        HasMultiple && (repeatAll || (shuffling ? shufflePosition > 0 : Index > 0));

    public bool CanStepNext(bool repeatAll, bool shuffling) =>
        HasMultiple && (repeatAll || (shuffling ? shufflePosition + 1 < shuffleOrder.Count : Index + 1 < files.Count));

    // The file index StepNext would move to without changing state, or -1 when playback would stop.
    public int NextIndex(bool repeatAll, bool shuffling)
    {
        if (shuffling && HasMultiple)
        {
            return shufflePosition + 1 < shuffleOrder.Count ? shuffleOrder[shufflePosition + 1] : -1;
        }
        if (Index + 1 < files.Count) return Index + 1;
        return repeatAll && files.Count > 0 ? 0 : -1;
    }

    // Rebuilds the shuffle around the current track after the list changes. Returns false when a single track
    // leaves nothing to shuffle, so the caller can turn shuffle off.
    public bool RefreshShuffleAfterChange(bool shuffling)
    {
        if (!HasMultiple)
        {
            ResetShuffle();
            return false;
        }
        if (shuffling) RebuildShuffle(Index);
        return shuffling;
    }

    // Shuffles every track, starting with the current one so it plays first.
    public void RebuildShuffle(int current)
    {
        shuffleOrder.Clear();
        if (files.Count == 0) return;
        shuffleOrder.Add(current);
        var remaining = Enumerable.Range(0, files.Count).Where(i => i != current).ToList();
        for (var i = remaining.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (remaining[i], remaining[j]) = (remaining[j], remaining[i]);
        }
        shuffleOrder.AddRange(remaining);
        shufflePosition = 0;
    }
}
