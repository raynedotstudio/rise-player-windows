using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>What the player does when the current track finishes on its own.</summary>
public enum TrackEndAction
{
    /// <summary>Open the current track again from the start.</summary>
    ReplayCurrent = 0,
    /// <summary>Step to the next track and open it.</summary>
    Advance = 1,
    /// <summary>Leave the finished track loaded and stop.</summary>
    Stop = 2,
}

/// <summary>What to do with a file's stored resume position after a playback tick.</summary>
public enum ResumeUpdate
{
    Keep = 0,
    Store = 1,
    Clear = 2,
}

/// <summary>How a freshly opened file returns to where it was left.</summary>
public enum ResumeStartKind
{
    FromStart = 0,
    /// <summary>Seek as soon as the file reports itself seekable.</summary>
    Seek = 1,
    /// <summary>Offer the position to the user.</summary>
    Offer = 2,
}

/// <summary>How a file starts, with the position to seek to or offer (0 for <see cref="ResumeStartKind.FromStart"/>).</summary>
public readonly record struct ResumeStart(ResumeStartKind Kind, long PositionMs);

/// <summary>One entry in the recently played list.</summary>
public sealed record RecentItem(string Path, string Title, string Artist, string Album, bool IsVideo);

/// <summary>Resume rules: which positions are worth keeping and how an opened file returns to one.</summary>
public static class RiseResume
{
    public static ResumeUpdate Update(long positionMs, long durationMs, long? storedMs)
    {
        Check(RiseNative.rise_resume_update(positionMs, durationMs, storedMs.HasValue, storedMs ?? 0, out var update));
        return update;
    }

    /// <param name="resumable">False for streams and discs, which never resume.</param>
    public static ResumeStart Start(long? storedMs, bool autoResume, bool resumable)
    {
        Check(RiseNative.rise_resume_start(storedMs.HasValue, storedMs ?? 0, autoResume, resumable, out var kind, out var ms));
        return new ResumeStart(kind, ms);
    }
}

/// <summary>
/// The recently played list in its stored form: an opaque string the shell keeps in settings.
/// Newest first, at most twelve entries, one per path.
/// </summary>
public static class RiseRecent
{
    public static RecentItem[] Parse(string stored)
    {
        Check(RiseNative.rise_recent_parse(stored, out var json));
        return TakeJson(json, RiseJsonContext.Default.RecentItemArray);
    }

    /// <summary>Puts <paramref name="item"/> first and returns the new stored form. A blank title falls back to the file name.</summary>
    public static string Record(string stored, RecentItem item)
    {
        Check(RiseNative.rise_recent_record(stored, Json(item, RiseJsonContext.Default.RecentItem), out var updated));
        return TakeString(updated);
    }

    /// <summary>Removes <paramref name="path"/>, compared without regard to case, and returns the new stored form.</summary>
    public static string Remove(string stored, string path)
    {
        Check(RiseNative.rise_recent_remove(stored, path, out var updated));
        return TakeString(updated);
    }
}
