using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A row of the queue, as far as its album goes.</summary>
public sealed record AlbumSong(int Position, string Path, string Album, string Artist);

/// <summary>So many songs from <paramref name="First"/> on, starting with the one at <paramref name="Start"/> among them.</summary>
public sealed record QueueWindow(int First, int Count, int Start);

/// <summary>
/// The queue's editing commands, as new playback orders for <see cref="PlaybackQueue.Arrange"/>. An order is positions in
/// the queue's list, first to play first. The current track always stays, and tracks already played stay before it.
/// </summary>
public static class QueueEdits
{
    /// <summary>
    /// The positions of the other songs of the album that plays, in the order they were added: for an album that is its
    /// own, even while the queue is shuffled.
    /// </summary>
    public static int[] RestOfAlbum(IEnumerable<AlbumSong> songs, int current) =>
        Ask("queue.restOfAlbum", With("songs", songs.ToArray(), Json.AlbumSongArray).Add("current", current), Json.Int32Array)!;

    /// <summary>The part of a long list to queue when one of its songs is picked: all of it would take minutes.</summary>
    public static QueueWindow Window(int songs, int picked) =>
        Ask("queue.window", With("songs", songs, Json.Int32).Add("picked", picked), Json.QueueWindow)!;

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
    public static int[] RemoveDuplicates(IReadOnlyList<int> order, int current, Func<int, PlaylistSong> song) =>
        Edit("queue.removeDuplicates", On(order, current).Add("songs", order.Select(song).ToArray(), Json.PlaylistSongArray));

    /// <summary>Sorts what is still to play by a name, such as the title. Songs that compare equal keep their order.</summary>
    public static int[] SortUpNext(IReadOnlyList<int> order, int current, Func<int, string> name) =>
        Edit("queue.sortByName", On(order, current).Add("names", order.Select(name).ToArray(), Json.StringArray));

    /// <summary>Sorts what is still to play by length, the shortest first.</summary>
    public static int[] SortUpNext(IReadOnlyList<int> order, int current, Func<int, TimeSpan> length) =>
        Edit("queue.sortByLength", On(order, current).Add("lengths", order.Select(i => (long)length(i).TotalMilliseconds).ToArray(), Json.Int64Array));

    public static int[] ReverseUpNext(IReadOnlyList<int> order, int current) => Edit("queue.reverseUpNext", On(order, current));

    /// <summary>Mixes up what is still to play, once: unlike shuffle mode, the new order can then be edited.</summary>
    public static int[] MixUpNext(IReadOnlyList<int> order, int current, Random random) =>
        Edit("queue.mixUpNext", On(order, current).Add("seed", random.NextInt64()));

    /// <summary>The songs of a list in another order each time.</summary>
    public static T[] Shuffled<T>(IReadOnlyList<T> songs) =>
        MixUpNext(Enumerable.Range(0, songs.Count).ToArray(), -1, Random.Shared).Select(at => songs[at]).ToArray();

    private static RiseArguments On(IReadOnlyList<int> order, int current) =>
        With("order", order.ToArray(), Json.Int32Array).Add("current", current);

    private static RiseArguments On(IReadOnlyList<int> order, int current, IEnumerable<int> picked) =>
        On(order, current).Add("picked", picked.ToArray(), Json.Int32Array);

    private static int[] Edit(string method, RiseArguments arguments) => Ask(method, arguments, Json.Int32Array)!;
}
