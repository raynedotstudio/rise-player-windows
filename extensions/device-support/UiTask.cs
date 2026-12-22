using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Rise.DeviceSupport;

// Runs an event handler's asynchronous work.
internal static class UiTask
{
    // An exception that leaves an async void handler ends the whole player. Pickers, dialogs and launches fail for
    // reasons a click should survive: a dialog is already open, or the device was unplugged.
    public static async void Run(Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex) { Debug.WriteLine($"Device page action failed: {ex}"); }
    }
}
