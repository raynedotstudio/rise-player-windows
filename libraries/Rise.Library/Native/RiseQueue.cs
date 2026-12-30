using System.Runtime.InteropServices;
using System.Text.Json.Serialization.Metadata;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>Owns a native play queue.</summary>
internal sealed class QueueHandle : SafeHandle
{
    public QueueHandle() : base(0, ownsHandle: true) { }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        RiseNative.rise_queue_destroy(handle);
        return true;
    }
}

/// <summary>The observable state of a queue.</summary>
public sealed record QueueState(ulong Revision, IReadOnlyList<string> Files, int Index, IReadOnlyList<int> ShuffleOrder, int ShufflePosition, bool CanUndo);

/// <summary>What removing tracks from a queue did.</summary>
public enum QueueRemoval
{
    Nothing,
    /// <summary>The current track plays on.</summary>
    Removed,
    /// <summary>The current track was one of them: the one that is current now must be opened.</summary>
    CurrentRemoved,
    /// <summary>Every track was picked. The queue is as it was, for the player to close.</summary>
    Everything,
}

/// <summary>What a song that was looked up did to a queue being filled from a list.</summary>
public enum QueueGathered
{
    /// <summary>The queue holds something else by now, so no more of the list belongs in it.</summary>
    Over,
    /// <summary>The song could not be found, and is left out.</summary>
    Nothing,
    /// <summary>It joined at the end.</summary>
    Appended,
    /// <summary>It joined among the others. A shuffle has to be made again.</summary>
    Inserted,
}

/// <summary>
/// A one-to-one binding of the core's play queue. Every call crosses into native code; use a
/// caching facade (such as <c>PlaybackQueue</c>) for state that the UI reads often.
/// </summary>
public sealed class RiseQueue : IDisposable
{
    private readonly QueueHandle _handle;

    /// <param name="seed">Makes shuffles reproducible; use a random value in production.</param>
    public RiseQueue(ulong seed)
    {
        Check(RiseNative.rise_queue_create(seed, out var raw));
        _handle = new QueueHandle();
        Marshal.InitHandle(_handle, raw);
    }

    /// <summary>
    /// The queue's state. When <paramref name="known"/> is at the current revision its file list is
    /// reused instead of copied across the boundary again.
    /// </summary>
    public QueueState Snapshot(QueueState? known = null)
    {
        Check(RiseNative.rise_queue_snapshot(_handle, known?.Revision ?? ulong.MaxValue, out var json));
        var dto = TakeJson(json, RiseJsonContext.Default.QueueSnapshotDto);
        var files = dto.Files ?? (IReadOnlyList<string>?)known?.Files ?? [];
        return new QueueState(dto.Revision, files, dto.Index, dto.ShuffleOrder, dto.ShufflePosition, dto.CanUndo);
    }

    public bool Replace(IReadOnlyList<string> paths, int index)
    {
        Check(RiseNative.rise_queue_replace(_handle, Paths(paths), (nuint)Math.Max(0, index), out var changed));
        return changed;
    }

    public void Insert(int at, IReadOnlyList<string> paths) => Check(RiseNative.rise_queue_insert(_handle, Index(at), Paths(paths)));

    public void Append(IReadOnlyList<string> paths) => Check(RiseNative.rise_queue_append(_handle, Paths(paths)));

    public bool RemoveAt(int position)
    {
        Check(RiseNative.rise_queue_remove_at(_handle, Index(position), out var wasCurrent));
        return wasCurrent;
    }

    public void Swap(int a, int b) => Check(RiseNative.rise_queue_swap(_handle, Index(a), Index(b)));

    public void Move(int from, int to) => Check(RiseNative.rise_queue_move(_handle, Index(from), Index(to)));

    /// <summary>Makes <paramref name="order"/> the order tracks play in, and removes every track it leaves out.</summary>
    public void Arrange(IReadOnlyList<int> order, bool shuffling) =>
        Check(RiseNative.rise_queue_arrange(_handle, Json(order as int[] ?? [.. order], RiseJsonContext.Default.Int32Array), shuffling));

    /// <summary><see cref="Arrange"/>, as an edit that can be undone. False when that is the order already.</summary>
    public bool Edit(IReadOnlyList<int> order, bool shuffling)
    {
        Check(RiseNative.rise_queue_edit(_handle, Json(order as int[] ?? [.. order], RiseJsonContext.Default.Int32Array), shuffling, out var changed));
        return changed;
    }

    /// <summary>Adds tracks at the end of what plays, or straight after the current one, without disturbing the order of the rest.</summary>
    public void Add(IReadOnlyList<string> paths, bool playNext, bool shuffling) =>
        Check(RiseNative.rise_queue_add(_handle, Paths(paths), playNext, shuffling));

    /// <summary>Removes the tracks at these positions, as an edit that can be undone.</summary>
    public QueueRemoval Remove(IReadOnlyCollection<int> positions, bool shuffling)
    {
        Check(RiseNative.rise_queue_remove(_handle, Json<int[]>([.. positions], RiseJsonContext.Default.Int32Array), shuffling, out var removal));
        return removal;
    }

    /// <summary>Takes the last edit back, and gives whether the queue shuffles now; null when there is nothing to undo.</summary>
    public bool? Undo(bool shuffling)
    {
        Check(RiseNative.rise_queue_undo(_handle, shuffling, out var undone, out var nowShuffling));
        return undone ? nowShuffling : null;
    }

    /// <summary>
    /// Starts a queue with the first song of a list of <paramref name="total"/>, the rest of which are looked up while it
    /// plays. Gives the places of the others, in the order to look them up.
    /// </summary>
    public int[] BeginGathering(string path, int place, int total)
    {
        Check(RiseNative.rise_queue_begin_gathering(_handle, path, Index(place), Index(total), out var json));
        return TakeJson(json, RiseJsonContext.Default.Int32Array);
    }

    /// <summary>Adds the song at this place in the list, or passes over it when <paramref name="path"/> is null.</summary>
    public QueueGathered Gather(int place, string? path, bool shuffling)
    {
        Check(RiseNative.rise_queue_gather(_handle, Index(place), path, shuffling, out var gathered));
        return gathered;
    }

    /// <summary>Puts a copy of a song from another source wherever the song is, now and as more of its list is found.</summary>
    public void ReplaceSong(string path, string copy) => Check(RiseNative.rise_queue_replace_song(_handle, path, copy));

    /// <summary>Whether nothing follows the current track, so that Smart queue may add songs.</summary>
    public bool RunsOut(byte repeat, bool shuffling)
    {
        Check(RiseNative.rise_queue_runs_out(_handle, repeat, shuffling, out var runsOut));
        return runsOut;
    }

    public void Clear() => Check(RiseNative.rise_queue_clear(_handle));

    public void SetIndex(int index) => Check(RiseNative.rise_queue_set_index(_handle, Index(index)));

    public void SetShufflePosition(int position) => Check(RiseNative.rise_queue_set_shuffle_position(_handle, Index(position)));

    public void ResetShuffle() => Check(RiseNative.rise_queue_reset_shuffle(_handle));

    public void RebuildShuffle(int first) => Check(RiseNative.rise_queue_rebuild_shuffle(_handle, Index(first)));

    /// <summary>Rebuilds the shuffle after the list changed; false means shuffle should turn off.</summary>
    public bool RefreshShuffleAfterChange(bool shuffling)
    {
        Check(RiseNative.rise_queue_refresh_shuffle(_handle, shuffling, out var keep));
        return keep;
    }

    public (bool Previous, bool Next) CanStep(bool repeatAll, bool shuffling)
    {
        Check(RiseNative.rise_queue_can_step(_handle, repeatAll, shuffling, out var previous, out var next));
        return (previous, next);
    }

    public bool StepPrevious(bool repeatAll, bool shuffling)
    {
        Check(RiseNative.rise_queue_step_previous(_handle, repeatAll, shuffling, out var moved));
        return moved;
    }

    public bool StepNext(bool repeatAll, bool shuffling)
    {
        Check(RiseNative.rise_queue_step_next(_handle, repeatAll, shuffling, out var moved));
        return moved;
    }

    /// <summary>The track that would play next, or -1 when playback would stop.</summary>
    public int NextIndex(bool repeatAll, bool shuffling)
    {
        Check(RiseNative.rise_queue_next_index(_handle, repeatAll, shuffling, out var has, out var index));
        return has ? checked((int)index) : -1;
    }

    /// <summary>What follows a track that finished on its own. <paramref name="repeat"/> is 0 = off, 1 = all, 2 = one.</summary>
    public TrackEndAction TrackEndAction(byte repeat, bool shuffling, bool stopsAfter)
    {
        Check(RiseNative.rise_queue_track_end_action(_handle, repeat, shuffling, stopsAfter, out var action));
        return action;
    }

    /// <summary>What to get ready while the current track plays.</summary>
    public QueueUpcoming Upcoming(byte repeat, bool shuffling, bool stopsAfter)
    {
        Check(RiseNative.rise_queue_upcoming(_handle, repeat, shuffling, stopsAfter, out var json));
        return TakeJson(json, RiseJsonContext.Default.QueueUpcoming);
    }

    /// <summary>The player went on to a track by itself. False when that is not what follows any more.</summary>
    public bool WentOnTo(string path, bool repeatAll, bool shuffling)
    {
        Check(RiseNative.rise_queue_went_on_to(_handle, path, repeatAll, shuffling, out var moved));
        return moved;
    }

    /// <summary>Has the files of its folder play around a file that was opened alone. False when nothing changed.</summary>
    public bool FillFromFolder(string path, IReadOnlyList<string> files, bool shuffling)
    {
        Check(RiseNative.rise_queue_fill_from_folder(_handle, path, Paths(files), shuffling, out var filled));
        return filled;
    }

    /// <summary>Takes out what is on a drive. Everything when the current track is on it, and the queue is as it was.</summary>
    public QueueRemoval DropUnder(string root)
    {
        Check(RiseNative.rise_queue_drop_under(_handle, root, out var removal));
        return removal;
    }

    /// <summary>Where a song is that was put on elsewhere: the current one, or else the next time it comes. Null when it is not queued.</summary>
    public int? Find(string path) => Ask("find", new RiseArguments().Add("path", path), RiseJsonContext.Default.NullableInt32);

    /// <summary>Makes a track current without disturbing the order: a shuffle carries on from where that track is in it.</summary>
    public void JumpTo(int index, bool shuffling) =>
        Ask("jumpTo", new RiseArguments().Add("index", index).Add("shuffling", shuffling), RiseJsonContext.Default.JsonElement);

    /// <summary>The songs to tell Spotify follow. <paramref name="next"/> is what plays next by itself.</summary>
    public string[] ForSpotify(string? next, bool shuffling) =>
        Ask("forSpotify", new RiseArguments().Add("next", next).Add("shuffling", shuffling), RiseJsonContext.Default.StringArray)!;

    /// <summary>
    /// Has what Spotify plays after the current song play after it here too. False when that is so already; otherwise the
    /// queue is not shuffled any more.
    /// </summary>
    public bool TakeFromSpotify(string[] theirs, bool shuffling) =>
        Ask("takeFromSpotify", new RiseArguments().Add("theirs", theirs, RiseJsonContext.Default.StringArray).Add("shuffling", shuffling),
            RiseJsonContext.Default.Boolean);

    private unsafe T? Ask<T>(string method, RiseArguments arguments, JsonTypeInfo<T> type)
    {
        fixed (byte* args = arguments.Finish())
        {
            Check(RiseNative.rise_queue_call(_handle, method, args, out var answer));
            return TakeJson(answer, type);
        }
    }

    /// <summary>The order tracks play in: the shuffle order when shuffling, otherwise list order.</summary>
    public int[] PlaybackOrder(bool shuffling)
    {
        Check(RiseNative.rise_queue_playback_order(_handle, shuffling, out var json));
        return TakeJson(json, RiseJsonContext.Default.Int32Array);
    }

    public void Dispose() => _handle.Dispose();

    private static string Paths(IReadOnlyList<string> paths) =>
        Json(paths as string[] ?? [.. paths], RiseJsonContext.Default.StringArray);

    private static nuint Index(int value) =>
        value >= 0 ? (nuint)value : throw new ArgumentOutOfRangeException(nameof(value), value, "Positions cannot be negative.");
}
