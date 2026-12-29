using System;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Rise.App.Player;

/// <summary>The content hub's home page on its own, shown when nothing is playing and the hub is closed.</summary>
public sealed partial class StandaloneHomePage : UserControl
{
    private readonly PlayerViewModel viewModel;
    private readonly HubHomePage home;

    internal StandaloneHomePage(PlayerViewModel viewModel, IPlayerSettings settings)
    {
        this.viewModel = viewModel;
        InitializeComponent();
        Title.Text = Strings.Get("ContentHub_Home.Content");
        home = new HubHomePage(viewModel, settings);
        home.ShowAlbumRequested += (_, item) => ShowAlbumRequested?.Invoke(this, item);
        home.ShowArtistRequested += (_, item) => ShowArtistRequested?.Invoke(this, item);
        HomeHost.Content = home;
        MountHomeAction();
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        // What was played last has usually changed by the time this page comes back.
        Loaded += (_, _) => home.Refresh();
    }

    /// <summary>Lets go of what outlives the page, so that it can be freed. It is not shown again.</summary>
    internal void Close()
    {
        viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        HomeActionHost.Content = null;
    }

    internal event EventHandler? SettingsRequested;
    internal event EventHandler? ContentHubRequested;
    internal event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    internal event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.HomeActionElement)) MountHomeAction();
    }

    private void MountHomeAction()
    {
        HomeActionHost.Content = viewModel.HomeActionElement;
        HomeActionHost.Visibility = (viewModel.HomeActionElement is not null).ToVisibility();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);

    private void OnContentHubClick(object sender, RoutedEventArgs e) => ContentHubRequested?.Invoke(this, EventArgs.Empty);

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!viewModel.CanOpenSource || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Strings.Get("Home_DropToPlay");
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (!viewModel.CanOpenSource || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var data = e.DataView;
        viewModel.Run(async () =>
        {
            var items = await data.GetStorageItemsAsync();
            var files = items.OfType<StorageFile>().Select(file => file.Path).Where(MediaFormats.IsSupported)
                .Concat(items.OfType<StorageFolder>().Select(folder => DiscAddress.InFolder(folder.Path)).OfType<string>()).ToList();
            if (files.Count > 0) await viewModel.OpenAsync(files);
        });
    }
}
