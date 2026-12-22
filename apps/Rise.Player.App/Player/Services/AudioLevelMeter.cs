using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Rise.App.Player.Services;

/// <summary>
/// How loud the PC's speakers are at this moment, from the meter Windows keeps for every output, so it follows whatever
/// is playing the song. Windows is asked on a background thread and <see cref="Peak"/> only reads the last answer.
/// Without a working output the level stays 0.
/// </summary>
internal sealed class AudioLevelMeter : IDisposable
{
    private const int PollMs = 25;
    // The user can switch from speakers to headphones, so the output is looked up again now and then.
    private const int PollsPerOutput = 120;

    private readonly Lock gate = new();
    private readonly Timer timer;
    private IAudioMeterInformation? meter;
    private int pollsLeft;
    private bool isRunning;
    private volatile float peak;

    internal AudioLevelMeter() => timer = new Timer(_ => Poll());

    internal double Peak => peak;

    internal void SetRunning(bool running)
    {
        lock (gate)
        {
            if (isRunning == running) return;
            isRunning = running;
            timer.Change(running ? 0 : Timeout.Infinite, running ? PollMs : Timeout.Infinite);
            if (!running) Release();
        }
    }

    public void Dispose()
    {
        SetRunning(false);
        timer.Dispose();
    }

    private void Poll()
    {
        // A poll that finds the last one still going has nothing to add.
        if (!gate.TryEnter()) return;
        try
        {
            if (!isRunning) return;
            if (pollsLeft-- <= 0)
            {
                Release();
                pollsLeft = PollsPerOutput;
                meter = OpenDefaultOutput();
            }
            peak = meter is not null && meter.GetPeakValue(out var value) >= 0 ? value : 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            // The output went away. The next look finds what replaced it.
            Release();
        }
        finally
        {
            gate.Exit();
        }
    }

    private void Release()
    {
        if (meter is not null) Marshal.ReleaseComObject(meter);
        meter = null;
        pollsLeft = 0;
        peak = 0;
    }

    private static IAudioMeterInformation? OpenDefaultOutput()
    {
        const int render = 0, multimedia = 1, allContexts = 23;
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        try
        {
            if (devices.GetDefaultAudioEndpoint(render, multimedia, out var output) < 0) return null;
            var id = typeof(IAudioMeterInformation).GUID;
            var result = output.Activate(ref id, allContexts, IntPtr.Zero, out var found);
            Marshal.ReleaseComObject(output);
            return result < 0 ? null : (IAudioMeterInformation)found;
        }
        finally
        {
            Marshal.ReleaseComObject(devices);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, int contexts, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object found);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
