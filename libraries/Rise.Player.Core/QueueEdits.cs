using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.App.Player;

/// <summary>
/// The queue's editing commands, as new playback orders for <see cref="PlaybackQueue.Arrange"/>. An order is positions in
/// the queue's list, first to play first. The current track always stays, and tracks already played stay before it.
/// </summary>
public static class QueueEdits
{
    /// <summary>Puts <paramref name="picked"/> straight after the current track, in the order they already play in.</summary>
    public static int[] PlayNext(IReadOnlyList<int> order, int current, IEnumerable<int> picked)
    {
        var (rest, moved) = Take(order, current, picked);
        rest.InsertRange(rest.IndexOf(current) + 1, moved);
        return [.. rest];
    }

    /// <summary>Puts <paramref name="picked"/> at the end.</summary>
    public static int[] PlayLast(IReadOnlyList<int> order, int current, IEnumerable<int> picked)
    {
        var (rest, moved) = Take(order, current, picked);
        rest.AddRange(moved);
        return [.. rest];
    }

    /// <summary>
    /// Moves tracks to sit straight before <paramref name="before"/>, or at the end when it is null. Dropping them on
    /// themselves changes nothing.
    /// </summary>
    public static int[] MoveBefore(IReadOnlyList<int> order, int current, IEnumerable<int> picked, int? before)
    {
        var chosen = picked.ToHashSet();
        // Where the target is itself being moved, the next track that stays put marks the same place.
        if (before is { } target && chosen.Contains(target))
        {
            var at = IndexOf(order, target);
            before = at < 0 ? null : order.Skip(at).Where(i => !chosen.Contains(i)).Select(i => (int?)i).FirstOrDefault();
        }
        var (rest, moved) = Take(order, current, chosen);
        var to = before is { } stays ? rest.IndexOf(stays) : -1;
        rest.InsertRange(to < 0 ? rest.Count : to, moved);
        return [.. rest];
    }

    /// <summary>Moves one track a place earlier or later, but never past the current track.</summary>
    public static int[] Nudge(IReadOnlyList<int> order, int current, int track, int offset)
    {
        var result = order.ToArray();
        var from = Array.IndexOf(result, track);
        var to = from + offset;
        if (from < 0 || to < 0 || to >= result.Length || track == current || result[to] == current) return result;
        (result[from], result[to]) = (result[to], result[from]);
        return result;
    }

    public static int[] Remove(IReadOnlyList<int> order, int current, IEnumerable<int> picked)
    {
        var chosen = picked.ToHashSet();
        return [.. order.Where(i => i == current || !chosen.Contains(i))];
    }

    /// <summary>Removes everything after the current track.</summary>
    public static int[] ClearUpNext(IReadOnlyList<int> order, int current) => [.. order.Take(IndexOf(order, current) + 1)];

    /// <summary>Removes everything before the current track.</summary>
    public static int[] ClearPlayed(IReadOnlyList<int> order, int current) => [.. order.Skip(IndexOf(order, current))];

    /// <summary>Keeps one of each song. The current one is kept over its copies, and otherwise the first to play is.</summary>
    public static int[] RemoveDuplicates(IReadOnlyList<int> order, int current, Func<int, string> songKey)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { songKey(current) };
        return [.. order.Where(i => i == current || seen.Add(songKey(i)))];
    }

    /// <summary>Sorts what is still to play. Songs that compare equal keep their order.</summary>
    public static int[] SortUpNext<TKey>(IReadOnlyList<int> order, int current, Func<int, TKey> key, IComparer<TKey>? comparer = null) =>
        WithUpNext(order, current, upNext => upNext.OrderBy(key, comparer));

    public static int[] ReverseUpNext(IReadOnlyList<int> order, int current) => WithUpNext(order, current, upNext => upNext.Reverse());

    /// <summary>Mixes up what is still to play, once: unlike shuffle mode, the new order can then be edited.</summary>
    public static int[] MixUpNext(IReadOnlyList<int> order, int current, Random random) =>
        WithUpNext(order, current, upNext =>
        {
            var mixed = upNext.ToArray();
            random.Shuffle(mixed);
            return mixed;
        });

    private static int[] WithUpNext(IReadOnlyList<int> order, int current, Func<IEnumerable<int>, IEnumerable<int>> change)
    {
        var start = IndexOf(order, current) + 1;
        return [.. order.Take(start), .. change(order.Skip(start))];
    }

    private static (List<int> Staying, List<int> Moved) Take(IReadOnlyList<int> order, int current, IEnumerable<int> picked)
    {
        var chosen = picked.ToHashSet();
        chosen.Remove(current);
        return (order.Where(i => !chosen.Contains(i)).ToList(), order.Where(chosen.Contains).ToList());
    }

    private static int IndexOf(IReadOnlyList<int> order, int value)
    {
        for (var i = 0; i < order.Count; i++)
            if (order[i] == value) return i;
        return -1;
    }
}
