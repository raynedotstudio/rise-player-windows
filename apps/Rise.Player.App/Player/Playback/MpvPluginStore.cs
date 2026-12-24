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

    internal sealed record ImportResult(IReadOnlyList<string> Imported, IReadOnlyList<string> Rejected);

    internal static async Task<ImportResult> PickAndImportAsync(IFilePicker picker)
    {
        var files = await picker.PickMultipleFilesAsync(new[] { ".lua", ".js", ".so", ".dll", ".dylib" });
        if (files.Count == 0) return new ImportResult(Array.Empty<string>(), Array.Empty<string>());

        var dir = GetScriptsFolder();
        var imported = new List<string>();
        var rejected = new List<string>();
        foreach (var file in files)
        {
            if (!CoreFiles.IsPlugin(file))
            {
                rejected.Add(Path.GetFileName(file));
                continue;
            }
            var dest = Path.Combine(dir, Path.GetFileName(file));
            File.Copy(file, dest, overwrite: true);
            imported.Add(dest);
        }
        return new ImportResult(imported, rejected);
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
