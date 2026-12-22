using System.Runtime.InteropServices;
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
public sealed record QueueState(ulong Revision, IReadOnlyList<string> Files, int Index, IReadOnlyList<int> ShuffleOrder, int ShufflePosition);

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
        return new QueueState(dto.Revision, files, dto.Index, dto.ShuffleOrder, dto.ShufflePosition);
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
    public TrackEndAction TrackEndAction(byte repeat, bool shuffling)
    {
        Check(RiseNative.rise_queue_track_end_action(_handle, repeat, shuffling, out var action));
        return action;
    }

    /// <summary>The track to preload for a gapless change, or -1 while the current track repeats or the next is unknown.</summary>
    public int PreloadIndex(byte repeat, bool shuffling)
    {
        Check(RiseNative.rise_queue_preload_index(_handle, repeat, shuffling, out var has, out var index));
        return has ? checked((int)index) : -1;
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
