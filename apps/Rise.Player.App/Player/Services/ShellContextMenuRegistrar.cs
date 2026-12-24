using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal static class ShellContextMenuRegistrar
{
    private const string MenuKeyName = "RiseMediaSuite";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    private static string IconFolder => Path.Combine(AppContext.BaseDirectory, "Assets", "Amm");

    internal static string PropertiesIconPath => Path.Combine(IconFolder, "properties.ico");

    // The shell menu is registered before extensions load, so it checks the installed manifests instead of loaded state.
    private const string AmmManifestId = "risems-ex-amm";

    internal static bool IsAmmInstalled() =>
        PlayerSettingsStore.Instance.IsComponentEnabled("Amm") &&
        Player.Extensions.ExtensionStore.Packages.Installed().Any(manifest => manifest.Id == AmmManifestId);

    internal static void Register()
    {
        try
        {
            var exe = Environment.ProcessPath;
            var (showMenu, showProps, showConv) = PlayerSettingsStore.Instance.LoadAmmContextMenu();
            var installed = IsAmmInstalled() && !string.IsNullOrEmpty(exe) && showMenu && (showProps || showConv);

            foreach (var ext in MediaFormats.Extensions)
            {
                var shellPath = $@"Software\Classes\SystemFileAssociations\{ext}\shell";
                if (!installed)
                {
                    Registry.CurrentUser.DeleteSubKeyTree($@"{shellPath}\{MenuKeyName}", throwOnMissingSubKey: false);
                    continue;
                }

                using var parent = Registry.CurrentUser.CreateSubKey($@"{shellPath}\{MenuKeyName}");
                if (parent == null) continue;
                parent.SetValue("MUIVerb", "Rise Metadata Manager");
                parent.SetValue("Icon", $"\"{PropertiesIconPath}\",0");
                parent.SetValue("SubCommands", "");

                if (showProps)
                    RegisterSubVerb(parent, "01_AmmProperties", "Edit metadata (Properties)", $"\"{exe}\" --amm-properties \"%1\"");
                else
                    parent.DeleteSubKeyTree(@"shell\01_AmmProperties", throwOnMissingSubKey: false);

                if (showConv)
                {
                    RegisterSubVerb(parent, "02_AmmScrape", "Scrape", $"\"{exe}\" --amm-convert \"%1\"");
                    RegisterSubVerb(parent, "03_AmmConvert", "Convert to...", $"\"{exe}\" --amm-convert \"%1\"");
                }
                else
                {
                    parent.DeleteSubKeyTree(@"shell\02_AmmScrape", throwOnMissingSubKey: false);
                    parent.DeleteSubKeyTree(@"shell\03_AmmConvert", throwOnMissingSubKey: false);
                }
            }

            // Notify Windows Explorer immediately so context menu changes apply live.
            SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            AppLog.Append("extensions.log", $"Unable to register Rise Metadata Manager context menu: {ex}");
        }
    }

    private static void RegisterSubVerb(RegistryKey parent, string verb, string label, string command)
    {
        using var sub = parent.CreateSubKey($@"shell\{verb}");
        if (sub == null) return;
        sub.SetValue("", label);
        using var cmd = sub.CreateSubKey("command");
        cmd?.SetValue("", command);
    }
}
