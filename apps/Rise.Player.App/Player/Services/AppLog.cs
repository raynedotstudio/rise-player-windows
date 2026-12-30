using System;
using System.IO;
using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player.Services;

// Adds lines with the time to a log file in the app's local folder. Logging failures are ignored so they never mask the original error.
internal static class AppLog
{
    public static void Append(string fileName, string message)
    {
        try
        {
            var file = Path.Combine(AppFolders.Here.State, fileName);
            Ask("log.append", With("file", file).Add("message", message), Json.JsonElement);
        }
        // Without the native library there is an error to log too, and nothing to log it with.
        catch (Exception ex) when (ex is RiseCoreException or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or TypeInitializationException)
        {
        }
    }
}
