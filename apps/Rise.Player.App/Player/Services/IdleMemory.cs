using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Rise.App.Player.Services;

/// <summary>
/// Hands memory that nothing is using back to Windows. Most of what opening pages and starting songs brings in is not
/// touched again, but Windows leaves it with the app until memory runs short. What is still needed comes back by itself
/// as it is used, which takes a moment, so while little is in use this waits until the listener has left the app alone.
/// </summary>
internal static class IdleMemory
{
    private const long WorthReleasing = 60L * 1024 * 1024;
    private const uint IdleMs = 5_000;
    // With this much in use, a short pause in clicking and scrolling is enough.
    private const long Plenty = 75L * 1024 * 1024;
    private const uint ShortIdleMs = 1_000;
    // With this much, it does not wait at all. A video plays on without missing a frame, as it only uses about a third
    // of what opening it took.
    private const long TooMuch = 80L * 1024 * 1024;
    // This much is mostly what the last page or song left behind, so even a release just before does not put it off.
    private const long FarTooMuch = 86L * 1024 * 1024;
    private const long SoonGapMs = 1_000;
    // Unless it is back at once each time. Then it is needed, as for a 4K video, and is left alone for a while.
    private const int MostSoonInARow = 6;
    private const long NeededGapMs = 15_000;
    private const long ShortestGapMs = 2_000;
    // Lyrics over motion art bring in another 30 MB in ten seconds that they do not go on using.
    private const long LongestGapMs = 6_000;
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(0.5);
    private static readonly Timer Timer = new(_ => Check());
    private static int isChecking;
    private static long lastRelease = -LongestGapMs;
    private static long gapMs = ShortestGapMs;
    private static int soonInARow;

    /// <summary>Lists the web player's processes, without the one that decrypts and plays its songs.</summary>
    internal static Func<IReadOnlyList<int>>? BrowserProcesses { get; set; }

    /// <summary>Set while a video plays, when no input does not mean that nothing is going on.</summary>
    internal static volatile bool IsPlayingVideo;

    internal static void Start() => Timer.Change(CheckEvery, CheckEvery);

    private static void Check()
    {
        // A slow check is not joined by the next one.
        if (Interlocked.Exchange(ref isChecking, 1) != 0) return;
        try
        {
            var since = Environment.TickCount64 - lastRelease;
            if (since < SoonGapMs) return;
            var idle = SinceLastInputMs();
            var isInUse = IsPlayingVideo || idle < ShortIdleMs;
            var isNeeded = soonInARow >= MostSoonInARow;
            if (isInUse && isNeeded && since < NeededGapMs) return;
            var isSoon = isInUse && since < gapMs;
            if (!isInUse && since < ShortestGapMs) return;
            if (!Release(isSoon ? FarTooMuch : isInUse ? TooMuch : idle < IdleMs ? Plenty : WorthReleasing)) return;
            soonInARow = isSoon && !isNeeded ? soonInARow + 1 : 0;
            // Waits a little longer each time the memory soon turns out to be needed after all.
            if (isInUse) gapMs = since < gapMs * 2 ? Math.Min(gapMs * 2, LongestGapMs) : ShortestGapMs;
        }
        finally
        {
            Volatile.Write(ref isChecking, 0);
        }
    }

    // Task Manager counts the web player's processes as the app's, and so does this.
    private static bool Release(long worthReleasing)
    {
        var handles = new List<IntPtr>();
        try
        {
            long total = 0;
            foreach (var id in new List<int>(BrowserProcesses?.Invoke() ?? []) { Environment.ProcessId })
            {
                var handle = OpenProcess(ProcessSetQuota | ProcessQueryInformation, false, id);
                if (handle == IntPtr.Zero) continue;
                handles.Add(handle);
                total += PrivateWorkingSet(handle);
            }
            if (total < worthReleasing) return false;
            foreach (var handle in handles) K32EmptyWorkingSet(handle);
            lastRelease = Environment.TickCount64;
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // The browser was closing; the next check sees what is left.
            return false;
        }
        finally
        {
            foreach (var handle in handles) CloseHandle(handle);
        }
    }

    private static long PrivateWorkingSet(IntPtr process)
    {
        var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
        return K32GetProcessMemoryInfo(process, ref counters, counters.Size) ? (long)counters.PrivateWorkingSet : 0;
    }

    private static uint SinceLastInputMs()
    {
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) ? unchecked((uint)Environment.TickCount - input.Time) : 0;
    }

    private const uint ProcessSetQuota = 0x0100;
    private const uint ProcessQueryInformation = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput
    {
        public uint Size;
        public uint Time;
    }

    // PROCESS_MEMORY_COUNTERS_EX2. Windows versions without it refuse the size, and nothing is released there.
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size;
        public uint PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool;
        public nuint PageFile, PeakPageFile, Private, PrivateWorkingSet;
        public ulong SharedCommit;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInput input);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32EmptyWorkingSet(IntPtr process);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(IntPtr process, ref MemoryCounters counters, uint size);
}
