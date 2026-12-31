using System;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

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
}
