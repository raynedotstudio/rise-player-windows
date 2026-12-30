using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// The equaliser, which the separate equaliser app changes too. What the two share, the presets and the filter are in the
/// shared core; this says where the shared file is.
/// </summary>
internal static class EqualiserBridge
{
    private static readonly string SharedStateFilePath = Path.Combine(AppFolders.Here.Shared, "equaliser.json");
    private static volatile Equaliser last = new("Flat", "", 0);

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

    internal static async Task<bool> IsInstalledAsync() =>
        PlayerSettingsStore.Instance.IsComponentEnabled("Equaliser") &&
        await Task.Run(() => RiseDesktop.HasEqualiser(AppContext.BaseDirectory));

    internal static Task LaunchAsync() => Task.Run(() => RiseDesktop.OpenEqualiser(AppContext.BaseDirectory));
}
