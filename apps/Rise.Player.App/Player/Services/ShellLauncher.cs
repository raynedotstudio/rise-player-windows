using System;
using System.Diagnostics;

namespace Rise.App.Player.Services;

// Launches Explorer. Errors are thrown so each caller can report them in its own way.
internal static class ShellLauncher
{
    internal static void RevealInExplorer(string path) =>
        Rise.Library.Native.RiseDesktop.Reveal(path);

    internal static void OpenFolderInExplorer(string folder) =>
        Rise.Library.Native.RiseDesktop.OpenFolder(folder);

    // Opens the RiseMM convert window for the file, the same action as the Explorer Convert item.
    internal static void OpenConvert(string path) =>
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--amm-convert \"{path}\"") { UseShellExecute = true });
}
