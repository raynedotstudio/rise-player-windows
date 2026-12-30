using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>What is kept on this device to show the library sooner, and what is hidden from it.</summary>
public sealed partial class SettingsStorageGroup : UserControl, ISettingsPart
{
    private bool initializing;

    public SettingsStorageGroup()
    {
        InitializeComponent();
        // The three buttons read the same; what each clears is only in the card around it.
        AutomationProperties.SetName(ClearAlbumArtCacheButton, Strings.Get("Settings_ClearAlbumArtCache.Header"));
        AutomationProperties.SetName(ClearArtistArtCacheButton, Strings.Get("Settings_ClearArtistArtCache.Header"));
        AutomationProperties.SetName(ClearVideoThumbnailsCacheButton, Strings.Get("Settings_ClearVideoThumbnailsCache.Header"));
        Loaded += (_, _) =>
        {
            LibraryHiddenStore.Changed += OnHiddenItemsChanged;
            UpdateUnhideAll();
        };
        Unloaded += (_, _) => LibraryHiddenStore.Changed -= OnHiddenItemsChanged;
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    public void SyncFromState()
    {
        initializing = true;
        try
        {
            UpdateUnhideAll();
            CacheAlbumArtToggle.IsOn = Preferences.CacheAlbumArt;
            CacheArtistArtToggle.IsOn = Preferences.CacheArtistArt;
            CacheVideoThumbnailsToggle.IsOn = Preferences.CacheVideoThumbnails;
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnHiddenItemsChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(UpdateUnhideAll);

    private void UpdateUnhideAll() => UnhideAllCard.Visibility = LibraryHiddenStore.Paths.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnUnhideAllClick(object sender, RoutedEventArgs e)
    {
        ViewModel.UnhideFiles(LibraryHiddenStore.Paths);
        UpdateUnhideAll();
    }

    private void OnCacheAlbumArtToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.CacheAlbumArt = CacheAlbumArtToggle.IsOn;
        StreamingLibraryStore.SettingsChanged();
    }

    private void OnClearAlbumArtCacheClick(object sender, RoutedEventArgs e)
    {
        PictureFolders.Clear(PictureKind.Albums);
        AlbumCardArtwork.ClearMemory();
    }

    private void OnCacheArtistArtToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.CacheArtistArt = CacheArtistArtToggle.IsOn;
    }

    private void OnClearArtistArtCacheClick(object sender, RoutedEventArgs e)
    {
        PictureFolders.Clear(PictureKind.Artists);
        ArtistCardArtwork.ClearMemory();
        Preferences.NotifyInternetArtistArtChanged();
    }

    private void OnCacheVideoThumbnailsToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.CacheVideoThumbnails = CacheVideoThumbnailsToggle.IsOn;
    }

    private void OnClearVideoThumbnailsCacheClick(object sender, RoutedEventArgs e)
    {
        PictureFolders.Clear(PictureKind.Videos);
        VideoThumbnailArtwork.ClearMemory();
    }
}
