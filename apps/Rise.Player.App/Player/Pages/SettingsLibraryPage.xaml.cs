using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Specialized;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Input;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

public sealed partial class SettingsLibraryPage : UserControl
{
    private bool initializing;

    private PlayerViewModel viewModel = null!;

    public SettingsLibraryPage()
    {
        StreamingServices = new StreamingServicesSettingsViewModel(new StreamingAuthService(() => XamlRoot), new UiDispatcher(DispatcherQueue));
        InitializeComponent();
        Loaded += (_, _) => StreamingServices.Subscribe();
        Unloaded += (_, _) => StreamingServices.Unsubscribe();
    }

    public StreamingServicesSettingsViewModel StreamingServices { get; }

    private void OnRemoveFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: LibraryFolderItem folder } &&
            ViewModel.RemoveFolderCommand.CanExecute(folder))
        {
            ViewModel.RemoveFolderCommand.Execute(folder);
        }
    }

    public PlayerViewModel ViewModel
    {
        get => viewModel;
        set
        {
            if (viewModel is not null) Unsubscribe(viewModel);
            viewModel = value;
            viewModel.LibraryFolders.CollectionChanged += OnLibraryFoldersChanged;
            viewModel.LibraryIndexer.IndexChanged += OnLibraryIndexChanged;
            LibraryHiddenStore.Changed += OnHiddenItemsChanged;
            UpdateSummary();
        }
    }

    internal SettingsViewModel Settings { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    internal void SetInitializing(bool value) => initializing = value;

    internal void ExpandLibraryLocations() => LibraryLocationsExpander.IsExpanded = true;

    internal void ExpandCdRipping()
    {
        CdRippingExpander.IsExpanded = true;
        DispatcherQueue.TryEnqueue(() => CdRippingExpander.StartBringIntoView());
    }

    private void Unsubscribe(PlayerViewModel previous)
    {
        previous.LibraryFolders.CollectionChanged -= OnLibraryFoldersChanged;
        previous.LibraryIndexer.IndexChanged -= OnLibraryIndexChanged;
        LibraryHiddenStore.Changed -= OnHiddenItemsChanged;
    }

    private void OnLibraryFoldersChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateSummary();

    private void OnLibraryIndexChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(UpdateSummary);

    private void OnHiddenItemsChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(UpdateUnhideAll);

    private void UpdateSummary() => LibraryLocationsExpander.Description = viewModel.LibrarySummary;

    private void UpdateUnhideAll() => UnhideAllCard.Visibility = LibraryHiddenStore.Paths.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnUnhideAllClick(object sender, RoutedEventArgs e)
    {
        viewModel.UnhideFiles(LibraryHiddenStore.Paths);
        UpdateUnhideAll();
    }

    internal void SyncFromState()
    {
        initializing = true;
        try
        {
            UpdateSummary();
            UpdateUnhideAll();
            StreamingServices.Refresh();
            AmmSection.Visibility = ShellContextMenuRegistrar.IsAmmInstalled() ? Visibility.Visible : Visibility.Collapsed;
            ShowRecentToggle.IsOn = Preferences.ShowRecentMedia;
            PositionHistoryToggle.IsOn = Preferences.PlaybackPositionHistory;
            AutoResumeToggle.IsOn = ResumeStore.AutoResume;
            AutoResumeToggle.IsEnabled = PositionHistoryToggle.IsOn;
            InternetArtistArtToggle.IsOn = Preferences.InternetArtistArt;
            CacheArtistArtToggle.IsOn = Preferences.CacheArtistArt;
            AnimatedArtToggle.IsOn = Preferences.AnimatedArt;
            CacheAlbumArtToggle.IsOn = Preferences.CacheAlbumArt;
            CacheVideoThumbnailsToggle.IsOn = Preferences.CacheVideoThumbnails;
            ArtistInfoToggle.IsOn = Preferences.ArtistInfo;
            AlbumInfoToggle.IsOn = Preferences.AlbumInfo;
            SimilarArtistsToggle.IsOn = Preferences.SimilarArtists;
            ComboBoxTagHelper.SelectByTag(CdRipFormatCombo, Preferences.CdRipFormat, selectFirstWhenMissing: true);
            ComboBoxTagHelper.SelectByTag(CdRipBitrateCombo, Preferences.CdRipBitrate.ToString(CultureInfo.InvariantCulture), selectFirstWhenMissing: true);
            UpdateCdRipBitrateEnabled();
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnCdRipFormatSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || CdRipFormatCombo.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString();
        if (string.IsNullOrEmpty(tag)) return;
        Preferences.CdRipFormat = CdRipper.NormaliseFormat(tag);
        UpdateCdRipBitrateEnabled();
    }

    private void OnCdRipBitrateSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || CdRipBitrateCombo.SelectedItem is not ComboBoxItem item) return;
        if (int.TryParse(item.Tag?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bitrate))
            Preferences.CdRipBitrate = CdRipper.NormaliseBitrate(bitrate);
    }

    private void UpdateCdRipBitrateEnabled()
    {
        var lossless = CdRipper.ParseFormat(Preferences.CdRipFormat) is CdRipFormat.Flac or CdRipFormat.Alac;
        CdRipBitrateCombo.IsEnabled = !lossless;
        CdRipBitrateCard.Opacity = lossless ? 0.5 : 1;
    }

    private void OnShowRecentToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.ShowRecentMedia = ShowRecentToggle.IsOn;
        ViewModel.RefreshRecentlyPlayed();
    }

    private void OnClearRecentMediaClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ClearRecentlyPlayed();
    }

    private void OnPositionHistoryToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.PlaybackPositionHistory = PositionHistoryToggle.IsOn;
        AutoResumeToggle.IsEnabled = PositionHistoryToggle.IsOn;
    }

    private void OnAutoResumeToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        ResumeStore.SetAutoResume(AutoResumeToggle.IsOn);
    }

    private void OnClearPositionHistoryClick(object sender, RoutedEventArgs e)
    {
        ResumeStore.ClearAll();
    }

    private void OnInternetArtistArtToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.InternetArtistArt = InternetArtistArtToggle.IsOn;
    }

    private void OnArtistInfoToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.ArtistInfo = ArtistInfoToggle.IsOn;
    }

    private void OnAlbumInfoToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.AlbumInfo = AlbumInfoToggle.IsOn;
    }

    private void OnSimilarArtistsToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.SimilarArtists = SimilarArtistsToggle.IsOn;
    }

    private void OnCacheArtistArtToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.CacheArtistArt = CacheArtistArtToggle.IsOn;
    }

    private void OnAnimatedArtToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.AnimatedArt = AnimatedArtToggle.IsOn;
    }

    private void OnClearArtistArtCacheClick(object sender, RoutedEventArgs e)
    {
        ArtworkCache.ClearArtists();
        ArtistCardArtwork.ClearMemory();
        Preferences.NotifyInternetArtistArtChanged();
    }

    private void OnCacheAlbumArtToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.CacheAlbumArt = CacheAlbumArtToggle.IsOn;
    }

    private void OnClearAlbumArtCacheClick(object sender, RoutedEventArgs e)
    {
        ArtworkCache.ClearAlbums();
        AlbumCardArtwork.ClearMemory();
    }

    private void OnCacheVideoThumbnailsToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.CacheVideoThumbnails = CacheVideoThumbnailsToggle.IsOn;
    }

    private void OnClearVideoThumbnailsCacheClick(object sender, RoutedEventArgs e)
    {
        ArtworkCache.ClearVideoThumbnails();
        VideoThumbnailArtwork.ClearMemory();
    }

}