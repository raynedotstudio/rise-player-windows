using System;

namespace Rise.App.Player;

public sealed record ChapterItem(string Title, double TimeMs, double EndMs = 0, bool IsIntro = false)
{
    // Start time and the span up to the next chapter, e.g. "1:02 - 3:45".
    public string TimeRange => $"{PlaybackTiming.FormatTime((long)TimeMs)} - {PlaybackTiming.FormatTime((long)EndMs)}";
}

// Time text and aspect-fit rules for playback. Pure functions with no UI or mpv dependencies.
public static class PlaybackTiming
{
    // Minutes:seconds, or hours:minutes:seconds from one hour on. Negative times clamp to zero.
    public static string FormatTime(long milliseconds)
    {
        var time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{(int)time.TotalMinutes}:{time.Seconds:00}";
    }

    // True when the video's aspect matches the area, so no letterbox or pillarbox bars show.
    public static bool VideoFitsArea(double videoAspect, double areaWidth, double areaHeight)
    {
        if (videoAspect <= 0 || areaWidth <= 0 || areaHeight <= 0) return false;
        return Math.Abs(areaWidth / areaHeight - videoAspect) / videoAspect < 0.01;
    }
}
