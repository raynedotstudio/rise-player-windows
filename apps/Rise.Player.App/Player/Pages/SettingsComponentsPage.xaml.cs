using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.IO;
using System.Threading.Tasks;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

public sealed partial class SettingsComponentsPage : UserControl
{
    private ExtensionsSettingsViewModel viewModel = null!;

    public SettingsComponentsPage()
    {
        InitializeComponent();
    }

    internal ExtensionsSettingsViewModel ViewModel
    {
        get => viewModel;
        set
        {
            viewModel = value;
            Bindings.Update();
        }
    }

    internal PlayerViewModel PlayerViewModel
    {
        set
        {
            AddPluginCard.Command = value.AddMpvPluginCommand;
            OpenPluginsFolderCard.Command = value.OpenMpvPluginsFolderCommand;
            // Not while the page is away, which would keep it for good. The list is read again when it is next shown.
            Loaded += (_, _) => value.MpvPluginsChanged += OnMpvPluginsChanged;
            Unloaded += (_, _) => value.MpvPluginsChanged -= OnMpvPluginsChanged;
        }
    }

    private void OnMpvPluginsChanged(object? sender, EventArgs e) => RebuildMpvPlugins();

    // Loads the list each time the page is shown, so it reflects installs and removals made elsewhere.
    internal void Refresh()
    {
        CoreSection.Refresh();
        viewModel.Run(viewModel.RefreshAsync);
        RebuildMpvPlugins();
    }

    private void RebuildMpvPlugins()
    {
        MpvPluginsList.Children.Clear();
        foreach (var path in MpvPluginStore.ListPlugins())
        {
            var card = new MpvPluginCard(path);
            card.RemoveRequested += OnRemovePluginRequested;
            MpvPluginsList.Children.Add(card);
        }
    }

    private void OnRemovePluginRequested(object? sender, string path)
    {
        _ = RemovePluginAsync(path);
    }

    private async Task RemovePluginAsync(string path)
    {
        var fileName = Path.GetFileName(path);
        var confirm = new ContentDialog
        {
            Title = Strings.Get("Settings_RemoveExtensionConfirm.Title"),
            Content = Strings.Format("Settings_RemoveExtensionConfirm.Content", fileName),
            PrimaryButtonText = Strings.Get("Settings_RemoveExtensionConfirm.PrimaryButtonText"),
            CloseButtonText = Strings.Get("Settings_RemoveExtensionConfirm.CloseButtonText"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };
        if (await confirm.ShowInAppThemeAsync() != ContentDialogResult.Primary) return;

        try
        {
            MpvPluginStore.Delete(path);
        }
        catch (Exception ex)
        {
            await ErrorDialog.ShowAsync(XamlRoot, ex);
        }
        RebuildMpvPlugins();
    }

    private void OnImportLocalClick(object sender, RoutedEventArgs e)
    {
        viewModel.Run(() => viewModel.Catalog.ImportLocalAsync((name, version) => ExtensionDialogs.ConfirmInstallAsync(XamlRoot, name, version)));
    }

    private void OnInstallRequested(object? sender, ExtensionListItem item)
    {
        viewModel.Run(async () =>
        {
            if (!await ExtensionDialogs.ConfirmInstallAsync(XamlRoot, item.Name, item.CatalogEntry!.Version)) return;
            await viewModel.InstallAsync(item);
        });
    }

    private void OnRemoveRequested(object? sender, ExtensionListItem item)
    {
        viewModel.Run(async () =>
        {
            if (!await ExtensionDialogs.ConfirmRemoveAsync(XamlRoot, viewModel.Catalog, item.Id)) return;
            await viewModel.RefreshAsync();
        });
    }
}
