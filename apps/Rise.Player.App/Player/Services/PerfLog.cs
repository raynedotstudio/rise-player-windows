using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;

namespace Rise.App.Player.Services;

// Timings for the things users feel: start-up stages (measured from process start), track opens and
// extension loads, plus memory once start-up settles. Written to performance.log in the local folder,
// so any build (Debug or Release, packaged as shipped) can be measured by launching it.
internal static class PerfLog
{
    private const string FileName = "performance.log";
    private static readonly long ProcessStartTicks = ReadProcessStart();
    private static bool firstFrameLogged;

    // A start-up stage, as milliseconds since the process started.
    internal static void Startup(string stage) =>
        Write($"startup {stage}: {SinceStart():F0} ms");

    // A measured operation, such as "open stream 840 ms".
    internal static void Measure(string what, long startTimestamp) =>
        Write($"{what}: {Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds:F0} ms");

    // Logs the first frame the compositor draws, which is when the window is actually visible.
    internal static void WatchFirstFrame()
    {
        if (firstFrameLogged) return;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering;
    }

    // Working set and managed heap once start-up has settled.
    internal static void MemoryAfter(TimeSpan delay) => _ = Task.Run(async () =>
    {
        await Task.Delay(delay).ConfigureAwait(false);
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        Write(string.Create(CultureInfo.InvariantCulture,
            $"memory after {delay.TotalSeconds:F0} s: working set {process.WorkingSet64 / 1048576} MB, private {process.PrivateMemorySize64 / 1048576} MB, managed heap {GC.GetTotalMemory(false) / 1048576} MB"));
    });

    private static void OnRendering(object? sender, object e)
    {
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering;
        if (firstFrameLogged) return;
        firstFrameLogged = true;
        Startup("first frame");
    }

    private static double SinceStart() =>
        TimeSpan.FromTicks(DateTime.UtcNow.Ticks - ProcessStartTicks).TotalMilliseconds;

    private static long ReadProcessStart()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception)
        {
            return DateTime.UtcNow.Ticks;
        }
    }

    private static void Write(string line) => AppLog.Append(FileName, line);
}
