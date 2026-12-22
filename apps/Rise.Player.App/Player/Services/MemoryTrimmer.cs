using System;
using System.Diagnostics;
using System.Threading;

namespace Rise.App.Player.Services;

/// <summary>
/// Gives memory back after something large has gone. A page's controls and pictures live outside the .NET heap and are
/// only freed when .NET collects the small objects that own them. That heap is too small to be collected often by itself,
/// so closed pages would stay in memory for minutes.
/// </summary>
internal static class MemoryTrimmer
{
    // Long enough for a page's animation and loading to finish, and for several quick changes to be tidied up at once.
    private static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(4);
    private static readonly Timer Timer = new(_ => Trim());

    /// <summary>Trims once nothing else has asked for a few seconds. Safe to call often, from any thread.</summary>
    internal static void TrimSoon() => Timer.Change(QuietTime, Timeout.InfiniteTimeSpan);

    private static void Trim()
    {
        var started = Stopwatch.GetTimestamp();
        // The first collection finds the controls nothing uses, and the second frees what they were holding.
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        PerfLog.Measure($"memory trim (paused {GC.GetGCMemoryInfo(GCKind.FullBlocking).PauseDurations[0].TotalMilliseconds:F0} ms)", started);
    }
}
