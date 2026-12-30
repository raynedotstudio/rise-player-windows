using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Rise.App.Player;

internal static class MpvPluginStore
{
    internal static string GetScriptsFolder()
    {
        string baseDir;
        try
        {
            baseDir = ApplicationData.Current.LocalFolder.Path;
        }
        catch
        {
            baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RiseMediaPlayer");
        }
        var dir = Path.Combine(baseDir, "mpv", "scripts");
        Directory.CreateDirectory(dir);
        return dir;
    }

    // The player works without its plugins.
    internal static string? TryGetScriptsFolder()
    {
        try { return GetScriptsFolder(); }
        catch (Exception) { return null; }
    }

    internal static IReadOnlyList<string> ListPlugins()
    {
        try
        {
            return CoreFiles.Plugins(GetScriptsFolder());
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    internal static async Task<ImportedPlugins> PickAndImportAsync(IFilePicker picker)
    {
        var files = await picker.PickMultipleFilesAsync(new[] { ".lua", ".js", ".so", ".dll", ".dylib" });
        return files.Count == 0 ? new ImportedPlugins([], []) : CoreFiles.ImportPlugins(files, GetScriptsFolder());
    }

    // Removes a plugin from the scripts folder. The running mpv keeps it loaded until the next start.
    internal static void Delete(string path) => File.Delete(path);

    internal static void OpenFolder()
    {
        try
        {
            ShellLauncher.OpenFolderInExplorer(GetScriptsFolder());
        }
        catch (Exception ex) { _ = ErrorDialog.ShowAsync(null, ex); }
    }
}
