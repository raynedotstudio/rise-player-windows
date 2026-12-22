using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private static volatile bool isWindowHidden;

    /// <summary>Trims once nothing else has asked for a few seconds. Safe to call often, from any thread.</summary>
    internal static void TrimSoon() => Timer.Change(QuietTime, Timeout.InfiniteTimeSpan);

    /// <summary>Told when the window is minimised or covered, when a pause cannot be seen.</summary>
    internal static void SetWindowHidden(bool hidden)
    {
        isWindowHidden = hidden;
        if (hidden) TrimSoon();
    }

    private static void Trim()
    {
        var started = Stopwatch.GetTimestamp();
        if (!isWindowHidden)
        {
            // Collecting in the background leaves the app free to draw. The most thorough kind stops it for as long as
            // several frames, which shows as a stutter just after a page or song has changed.
            GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
            TrimNativeHeaps();
            PerfLog.Measure("memory trim (background)", started);
            return;
        }
        // The first collection finds the controls nothing uses, and the second frees what they were holding.
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        TrimNativeHeaps();
        PerfLog.Measure($"memory trim (paused {GC.GetGCMemoryInfo(GCKind.FullBlocking).PauseDurations[0].TotalMilliseconds:F0} ms)", started);
    }

    // Controls and pictures are freed into Windows' own heaps, which keep the room for later unless asked to give it back.
    private static void TrimNativeHeaps()
    {
        const int optimizeResources = 3;
        var request = new HeapOptimizeResources { Version = 1 };
        HeapSetInformation(IntPtr.Zero, optimizeResources, ref request, (nuint)Marshal.SizeOf<HeapOptimizeResources>());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HeapOptimizeResources
    {
        public uint Version;
        public uint Flags;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HeapSetInformation(IntPtr heap, int informationClass, ref HeapOptimizeResources information, nuint length);
}
