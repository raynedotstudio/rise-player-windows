using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace Rise.App.Player.Services;

/// <summary>Tells when the windows of a start without the main window, such as an extension's from the file manager, have all
/// closed. The main window is there then too, unseen, and would keep the process running.</summary>
internal static class StandaloneWindows
{
    /// <summary>Runs <paramref name="onClosed"/> once, on this thread, when none of its windows can be seen any more.</summary>
    internal static void WhenClosed(Action onClosed)
    {
        var missed = 0;
        var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.Tick += (_, _) =>
        {
            // One window can open another as it closes.
            missed = AnyShown() ? 0 : missed + 1;
            if (missed < 2) return;
            timer.Stop();
            onClosed();
        };
        timer.Start();
    }

    private static bool AnyShown()
    {
        var found = false;
        WindowProc look = (window, _) => !(found = IsWindowVisible(window));
        EnumThreadWindows(GetCurrentThreadId(), look, 0);
        return found;
    }

    private delegate bool WindowProc(nint window, nint data);

    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowProc look, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
