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

    // Even a collection in the background stops the app for a few frames, which shows while a page is scrolled.
    private static readonly TimeSpan RestTime = TimeSpan.FromSeconds(0.7);
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);
    private static long waitingSince;

    /// <summary>Trims once nothing else has asked for a few seconds. Safe to call often, from any thread.</summary>
    internal static void TrimSoon() => Timer.Change(QuietTime, Timeout.InfiniteTimeSpan);

    // Rows and cards given something else to show since the last trim, and when the latest one was. Windows asks for a
    // collection in the middle of scrolling once enough has been left behind, so it is done before, in a pause.
    private const int ManyChanges = 20;
    private static int changes;
    private static long lastChange;
    private static volatile bool hasListMoved;

    /// <summary>Told each time a list gives a row or card another item, on the UI thread.</summary>
    internal static void OnListMoved()
    {
        lastChange = Stopwatch.GetTimestamp();
        if (++changes < ManyChanges) return;
        changes = 0;
        hasListMoved = true;
        Timer.Change(RestTime, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Told when the window is minimised or covered, when a pause cannot be seen.</summary>
    internal static void SetWindowHidden(bool hidden)
    {
        isWindowHidden = hidden;
        if (hidden) TrimSoon();
    }

    private static void Trim()
    {
        var started = Stopwatch.GetTimestamp();
        if (!isWindowHidden && IsInUse())
        {
            if (waitingSince == 0) waitingSince = started;
            if (Stopwatch.GetElapsedTime(waitingSince) < LongestWait)
            {
                Timer.Change(RestTime, Timeout.InfiniteTimeSpan);
                return;
            }
        }
        waitingSince = 0;
        if (!isWindowHidden)
        {
            // Collecting in the background leaves the app free to draw. The most thorough kind stops it for as long as
            // several frames, which shows as a stutter just after a page or song has changed.
            GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
            GC.WaitForPendingFinalizers();
            // A list that has come to rest will move again, and .NET would then close the gaps in its heap on the way.
            // Doing it now costs the same few frames while nothing moves.
            var closesGaps = hasListMoved;
            hasListMoved = false;
            GC.Collect(2, GCCollectionMode.Forced, blocking: closesGaps, compacting: closesGaps);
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

    private static bool IsInUse()
    {
        // A list glides on for a while after the fingers have left the touchpad.
        if (Stopwatch.GetElapsedTime(Volatile.Read(ref lastChange)) < RestTime) return true;
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        // The clock wraps, and so does the difference.
        return GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount - input.Time) < RestTime.TotalMilliseconds;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput input);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HeapSetInformation(IntPtr heap, int informationClass, ref HeapOptimizeResources information, nuint length);
}
