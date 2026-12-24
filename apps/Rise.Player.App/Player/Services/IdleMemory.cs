using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Rise.App.Player.Services;

/// <summary>
/// Hands memory that nothing is using back to Windows. Most of what opening pages and starting songs brings in is not
/// touched again, but Windows leaves it with the app until memory runs short. What is still needed comes back by itself
/// as it is used, which takes a moment, so this waits until the listener has left the app alone for a while.
/// </summary>
internal static class IdleMemory
{
    private const long WorthReleasing = 60L * 1024 * 1024;
    private const uint IdleMs = 5_000;
    // With this much in use, a short pause in clicking and scrolling is enough.
    private const long Plenty = 75L * 1024 * 1024;
    private const uint ShortIdleMs = 1_000;
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);
    private static readonly Timer Timer = new(_ => Check());

    /// <summary>Lists the web player's processes, without the one that decrypts and plays its songs.</summary>
    internal static Func<IReadOnlyList<int>>? BrowserProcesses { get; set; }

    /// <summary>Set while a video plays: its decoder uses all of its memory all the time.</summary>
    internal static volatile bool IsPlayingVideo;

    internal static void Start() => Timer.Change(CheckEvery, CheckEvery);

    private static void Check()
    {
        var idle = SinceLastInputMs();
        if (IsPlayingVideo || idle < ShortIdleMs) return;
        try
        {
            var processes = new List<int>(BrowserProcesses?.Invoke() ?? []) { Environment.ProcessId };
            var handles = new List<IntPtr>(processes.Count);
            try
            {
                long total = 0;
                foreach (var id in processes)
                {
                    var handle = OpenProcess(ProcessSetQuota | ProcessQueryInformation, false, id);
                    if (handle == IntPtr.Zero) continue;
                    handles.Add(handle);
                    var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
                    if (K32GetProcessMemoryInfo(handle, ref counters, counters.Size)) total += (long)counters.PrivateWorkingSet;
                }
                if (total < (idle < IdleMs ? Plenty : WorthReleasing)) return;
                foreach (var handle in handles) K32EmptyWorkingSet(handle);
            }
            finally
            {
                foreach (var handle in handles) CloseHandle(handle);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // The browser was closing; the next check sees what is left.
        }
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
