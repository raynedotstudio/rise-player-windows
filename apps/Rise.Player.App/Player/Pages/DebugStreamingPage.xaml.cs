using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

public sealed partial class DebugStreamingPage : UserControl
{
    public event EventHandler<LibraryHubEntry>? AlbumOpened;

    public DebugStreamingViewModel ViewModel { get; }

    internal DebugStreamingPage(IContentHubHost host)
    {
        ViewModel = new DebugStreamingViewModel(host, new StreamingAuthService(() => XamlRoot));
        ViewModel.AlbumOpened += (_, album) => AlbumOpened?.Invoke(this, album);
        InitializeComponent();
        ProviderNav.SelectedItem = ProviderNav.MenuItems[0];
        Loaded += async (_, _) => await ViewModel.EnsureActiveLoadedAsync();
    }

    private void OnProviderSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is not NavigationViewItem { Tag: string tag }) return;
        if (!Enum.TryParse<StreamingProvider>(tag, out var provider)) return;

        ViewModel.SelectedProvider = provider;
        AppleMusicHomeView.Visibility = provider == StreamingProvider.AppleMusic ? Visibility.Visible : Visibility.Collapsed;
        SpotifyHomeView.Visibility = provider == StreamingProvider.Spotify ? Visibility.Visible : Visibility.Collapsed;
    }
}
