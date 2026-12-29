using System;
using System.Threading;

namespace Rise.App.Player.Services;

/// <summary>
/// Frees a closed page. Its controls and pictures live outside the .NET heap and only go when .NET collects the small
/// objects that own them. That heap is too small to be collected often by itself, so closed pages would pile up.
/// </summary>
internal static class MemoryTrimmer
{
    // Waits for a pause in what the listener is doing, as finding what is unused takes a little of every thread's time.
    private static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(4);
    private static readonly Timer Timer = new(_ => Trim());
    private static int isWanted;

    /// <summary>Collects once the listener has paused. Safe to call often, from any thread.</summary>
    internal static void TrimSoon()
    {
        if (Interlocked.Exchange(ref isWanted, 1) == 0) Timer.Change(QuietTime, Timeout.InfiniteTimeSpan);
    }

    private static void Trim()
    {
        if (UserInput.Since < QuietTime)
        {
            Timer.Change(QuietTime, Timeout.InfiniteTimeSpan);
            return;
        }
        Volatile.Write(ref isWanted, 0);
        // In the background. The heap is a few megabytes, so it takes a few milliseconds, and .NET itself would not think it
        // worth it: it does not know how much the small objects hold on to.
        GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
    }
}
