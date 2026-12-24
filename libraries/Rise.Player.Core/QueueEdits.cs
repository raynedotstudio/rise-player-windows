using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>
/// The queue's editing commands, as new playback orders for <see cref="PlaybackQueue.Arrange"/>. An order is positions in
/// the queue's list, first to play first. The current track always stays, and tracks already played stay before it.
/// </summary>
public static class QueueEdits
{
    /// <summary>Puts <paramref name="picked"/> straight after the current track, in the order they already play in.</summary>
    public static int[] PlayNext(IReadOnlyList<int> order, int current, IEnumerable<int> picked) =>
        Edit("queue.playNext", On(order, current, picked));

    /// <summary>Puts <paramref name="picked"/> at the end.</summary>
    public static int[] PlayLast(IReadOnlyList<int> order, int current, IEnumerable<int> picked) =>
        Edit("queue.playLast", On(order, current, picked));

    /// <summary>
    /// Moves tracks to sit straight before <paramref name="before"/>, or at the end when it is null. Dropping them on
    /// themselves changes nothing.
    /// </summary>
    public static int[] MoveBefore(IReadOnlyList<int> order, int current, IEnumerable<int> picked, int? before) =>
        Edit("queue.moveBefore", On(order, current, picked).Add("before", before, Json.NullableInt32));

    /// <summary>Moves one track a place earlier or later, but never past the current track.</summary>
    public static int[] Nudge(IReadOnlyList<int> order, int current, int track, int offset) =>
        Edit("queue.nudge", On(order, current).Add("track", track).Add("offset", offset));

    public static int[] Remove(IReadOnlyList<int> order, int current, IEnumerable<int> picked) =>
        Edit("queue.remove", On(order, current, picked));

    /// <summary>Removes everything after the current track.</summary>
    public static int[] ClearUpNext(IReadOnlyList<int> order, int current) => Edit("queue.clearUpNext", On(order, current));

    /// <summary>Removes everything before the current track.</summary>
    public static int[] ClearPlayed(IReadOnlyList<int> order, int current) => Edit("queue.clearPlayed", On(order, current));

    /// <summary>Keeps one of each song. The current one is kept over its copies, and otherwise the first to play is.</summary>
    public static int[] RemoveDuplicates(IReadOnlyList<int> order, int current, Func<int, string> songKey) =>
        Edit("queue.removeDuplicates", On(order, current).Add("keys", order.Select(songKey).ToArray(), Json.StringArray));

    // Sorted here because names sort by the user's language, which the system knows.
    /// <summary>Sorts what is still to play. Songs that compare equal keep their order.</summary>
    public static int[] SortUpNext<TKey>(IReadOnlyList<int> order, int current, Func<int, TKey> key, IComparer<TKey>? comparer = null)
    {
        var all = order.ToArray();
        var start = Array.IndexOf(all, current) + 1;
        return [.. all.Take(start), .. all.Skip(start).OrderBy(key, comparer)];
    }

    public static int[] ReverseUpNext(IReadOnlyList<int> order, int current) => Edit("queue.reverseUpNext", On(order, current));

    /// <summary>Mixes up what is still to play, once: unlike shuffle mode, the new order can then be edited.</summary>
    public static int[] MixUpNext(IReadOnlyList<int> order, int current, Random random) =>
        Edit("queue.mixUpNext", On(order, current).Add("seed", random.NextInt64()));

    private static RiseArguments On(IReadOnlyList<int> order, int current) =>
        With("order", order.ToArray(), Json.Int32Array).Add("current", current);

    private static RiseArguments On(IReadOnlyList<int> order, int current, IEnumerable<int> picked) =>
        On(order, current).Add("picked", picked.ToArray(), Json.Int32Array);

    private static int[] Edit(string method, RiseArguments arguments) => Ask(method, arguments, Json.Int32Array)!;
}
