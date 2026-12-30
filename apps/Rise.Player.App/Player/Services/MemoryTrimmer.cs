using System;
using System.Runtime.InteropServices;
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
    // Someone who never pauses still gets their memory back.
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);
    // .NET and Windows Runtime objects own each other in chains, and each collection frees one link.
    private const int Passes = 3;
    private static readonly TimeSpan PassGap = TimeSpan.FromSeconds(1);
    private static readonly Timer Timer = new(_ => Trim());
    private static readonly Timer AwayTimer = new(_ => TrimWhenAway());
    private static int isWanted;
    private static int isWantedAgain;
    private static int owesFullTrim;
    private static long wantedAt;
    private static int pass;

    /// <summary>Collects once the listener has paused. Safe to call often, from any thread.</summary>
    internal static void TrimSoon()
    {
        if (Interlocked.Exchange(ref isWanted, 1) != 0)
        {
            // What is let go of from now on may come too late for the passes already made.
            Volatile.Write(ref isWantedAgain, 1);
            return;
        }
        Volatile.Write(ref wantedAt, Environment.TickCount64);
        Volatile.Write(ref pass, 0);
        Timer.Change(QuietTime, Timeout.InfiniteTimeSpan);
    }

    private static void Trim()
    {
        var isInFront = IsInFront();
        var isQuiet = !isInFront || UserInput.Since >= QuietTime;
        if (!isQuiet && Environment.TickCount64 - Volatile.Read(ref wantedAt) < LongestWait.TotalMilliseconds)
        {
            Timer.Change(QuietTime, Timeout.InfiniteTimeSpan);
            return;
        }
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        // In the background. The heap is a few megabytes, so it takes a few milliseconds, and .NET itself would not think it
        // worth it: it does not know how much the small objects hold on to.
        if (Volatile.Read(ref pass) == 0) Volatile.Write(ref isWantedAgain, 0);
        if (Interlocked.Increment(ref pass) < Passes)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
            Timer.Change(PassGap, Timeout.InfiniteTimeSpan);
            return;
        }
        Volatile.Write(ref isWanted, 0);
        if (isInFront && !(isQuiet && PerformancePlan.Current.TrimsFullyInFront))
        {
            // The rest can be felt: it holds up every thread, and what is given back has to be fetched again. It waits
            // until the listener is in another app, which is also when that app can use the memory.
            GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: false);
            GiveBackHeaps();
            Volatile.Write(ref owesFullTrim, 1);
        }
        else
        {
            TrimFully();
        }
        PerfLog.Measure("memory trim", started);
        if (Interlocked.Exchange(ref isWantedAgain, 0) != 0) TrimSoon();
    }

    /// <summary>Call when another app comes to the front. Does what was put off so as not to be felt.</summary>
    internal static void OnLeftFront()
    {
        if (Volatile.Read(ref owesFullTrim) != 0) AwayTimer.Change(QuietTime, Timeout.InfiniteTimeSpan);
    }

    private static void TrimWhenAway()
    {
        if (!IsInFront() && Interlocked.Exchange(ref owesFullTrim, 0) != 0) TrimFully();
    }

    private static void TrimFully()
    {
        Volatile.Write(ref owesFullTrim, 0);
        // Large pictures leave gaps between them that .NET otherwise keeps.
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GiveBackHeaps();
        if (PerformancePlan.Current.OffersPages) GiveBackPages();
    }

    // The mouse and keyboard may be busy in another app, which this one does not slow down.
    private static bool IsInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        return process == Environment.ProcessId;
    }

    // Windows keeps freed blocks of its own heaps, where the controls are, to hand out again. This has it give them back.
    private static void GiveBackHeaps()
    {
        var how = new HeapOptimizeResources { Version = 1 };
        HeapSetInformation(IntPtr.Zero, HeapOptimizeResourcesClass, ref how, (nuint)Marshal.SizeOf<HeapOptimizeResources>());
    }

    // Most of what the app has read and written so far is not needed again: what starting up used, and pages now closed.
    // Windows only takes it back when it runs short, so it is offered. What is still in use comes straight back, which takes
    // a moment.
    private static void GiveBackPages() => SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint minimum, nint maximum);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    private const int HeapOptimizeResourcesClass = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct HeapOptimizeResources
    {
        public uint Version;
        public uint Flags;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HeapSetInformation(IntPtr heap, int information, ref HeapOptimizeResources value, nuint size);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
