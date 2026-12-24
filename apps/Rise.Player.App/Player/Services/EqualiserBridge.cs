using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Storage;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.System;

namespace Rise.App.Player;

/// <summary>
/// The equaliser, which the separate equaliser app changes too. What the two share, the presets and the filter are in the
/// shared core; this finds the shared file and the app on Windows.
/// </summary>
internal static class EqualiserBridge
{
    private static readonly string SharedStateFilePath = ResolveSharedStateFilePath();
    private static volatile Equaliser last = new("Flat", "", 0);

    private static string ResolveSharedStateFilePath()
    {
        try
        {
            var folder = ApplicationData.Current.GetPublisherCacheFolder("RiseEqualiser");
            return Path.Combine(folder.Path, "equaliser.json");
        }
        catch
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RiseMediaPlayer");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "equaliser.json");
        }
    }

    internal const string ReleasesUrl = "https://github.com/raynedotstudio/risems-equaliser/releases";

    /// <summary>What was chosen last, in either app. While the file cannot be read, that is what it said before.</summary>
    internal static Equaliser ReadState()
    {
        try
        {
            last = Equaliser.Read(SharedStateFilePath);
        }
        catch (RiseCoreException ex)
        {
            Debug.WriteLine(ex);
        }
        return last;
    }

    internal static Equaliser Choose(SoundProfile profile) => last = Equaliser.Choose(SharedStateFilePath, profile.ToString());

    internal static async Task<bool> IsInstalledAsync()
    {
        if (!PlayerSettingsStore.Instance.IsComponentEnabled("Equaliser")) return false;
        try
        {
            var support = await Launcher.QueryUriSupportAsync(new Uri("risems-equaliser://open"), LaunchQuerySupportType.Uri);
            if (support == LaunchQuerySupportStatus.Available) return true;
        }
        catch { }
        return FindSiblingExecutable() != null;
    }

    internal static async Task LaunchAsync()
    {
        try
        {
            if (await Launcher.LaunchUriAsync(new Uri("risems-equaliser://open"))) return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or COMException)
        {
            Debug.WriteLine($"Equaliser URI launch failed: {ex.Message}");
        }

        var exe = FindSiblingExecutable()
            ?? throw new InvalidOperationException("The Rise Player equaliser could not be started. Install it from the releases page.");
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
    }

    private static string? FindSiblingExecutable()
    {
        try
        {
            var candidate = Path.Combine(AppContext.BaseDirectory, "RiseMS.Equaliser.exe");
            if (File.Exists(candidate)) return candidate;
        }
        catch { }
        return null;
    }
}
