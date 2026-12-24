using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player.Extensions;

// Shared install and remove flows, so Settings and the welcome screen confirm and report the same way.
internal static class ExtensionDialogs
{
    public static async Task<bool> ConfirmInstallAsync(XamlRoot xamlRoot, string name, string version)
    {
        var theme = xamlRoot.Content is FrameworkElement fe ? fe.ActualTheme : ElementTheme.Default;
        var confirm = new ContentDialog
        {
            Title = Strings.Get("Settings_InstallExtensionConfirm.Title"),
            Content = Strings.Format("Settings_InstallExtensionConfirm.Content", name, version),
            PrimaryButtonText = Strings.Get("Settings_InstallExtensionConfirm.PrimaryButtonText"),
            CloseButtonText = Strings.Get("Settings_InstallExtensionConfirm.CloseButtonText"),
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = theme,
            Background = LibraryHubController.ThemeBrush(theme, "AcrylicBackgroundFillColorDefaultBrush"),
            XamlRoot = xamlRoot
        };
        return await confirm.ShowAsync() == ContentDialogResult.Primary;
    }

    // Asks for confirmation, then removes the extension through the catalog view model. Returns true if it was removed.
    public static async Task<bool> ConfirmRemoveAsync(XamlRoot xamlRoot, ExtensionCatalogViewModel catalog, string id)
    {
        var name = ExtensionStore.Packages.Installed().FirstOrDefault(m => m.Id == id)?.Name ?? id;
        var theme = xamlRoot.Content is FrameworkElement fe ? fe.ActualTheme : ElementTheme.Default;
        var confirm = new ContentDialog
        {
            Title = Strings.Get("Settings_RemoveExtensionConfirm.Title"),
            Content = Strings.Format("Settings_RemoveExtensionConfirm.Content", name),
            PrimaryButtonText = Strings.Get("Settings_RemoveExtensionConfirm.PrimaryButtonText"),
            CloseButtonText = Strings.Get("Settings_RemoveExtensionConfirm.CloseButtonText"),
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = theme,
            Background = LibraryHubController.ThemeBrush(theme, "AcrylicBackgroundFillColorDefaultBrush"),
            XamlRoot = xamlRoot
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return false;
        return catalog.RemoveExtension(id, name);
    }
}
