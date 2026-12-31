using System;
using System.IO;
using System.Linq;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>What the player adds to the menu of files and discs in Explorer. The rest is in <c>rise-player-core/rise-desktop/src/file_menu.rs</c>.</summary>
internal static class FileMenu
{
    private const string AmmManifestId = "risems-ex-amm";

    // Asked before extensions load, so it goes by the installed manifests rather than by what is loaded.
    internal static bool IsAmmInstalled() =>
        PlayerSettingsStore.Instance.IsComponentEnabled("Amm") &&
        ExtensionStore.Packages.Installed().Any(manifest => manifest.Id == AmmManifestId);

    private static FileMenuPlan Plan
    {
        get
        {
            var (isShown, showsProperties, showsConvert) = PlayerSettingsStore.Instance.AmmContextMenu;
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Amm", "properties.ico");
            return new(Environment.ProcessPath ?? "", icon, IsAmmInstalled(), isShown, showsProperties, showsConvert);
        }
    }

    /// <summary>Has Explorer show what is in the settings now.</summary>
    internal static void Register()
    {
        try { RiseDesktop.RegisterFileMenu(Plan); }
        catch (RiseCoreException ex) { AppLog.Append("extensions.log", $"Unable to register Rise Metadata Manager context menu: {ex}"); }
    }

    internal static void RegisterDiscs()
    {
        if (Environment.ProcessPath is not { Length: > 0 } program) return;
        try { RiseDesktop.RegisterDiscs(program); }
        catch (RiseCoreException ex) { System.Diagnostics.Debug.WriteLine($"Unable to register CD/DVD shell verbs: {ex.Message}"); }
    }

    /// <summary>Answers Explorer, which started the program only for that.</summary>
    internal static void Serve() => RiseDesktop.ServeFileMenu(Plan);
}
