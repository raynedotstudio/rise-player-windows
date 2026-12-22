using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Hub;
using Rise.Library;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

public sealed partial class HubHomePage : UserControl
{
    private enum RecentSort
    {
        Recent,
        Title,
        Artist,
    }

    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private readonly List<LibraryHubEntry> cards = new();
    private readonly HashSet<LibraryHubEntry> videoCards = new();
    private bool showArt = true;
    private bool showTitle = true;
    private RecentSort sortField = RecentSort.Recent;
    private LibraryCardSize cardSize = LibraryCardSize.Medium;
    private readonly List<(RecentSort Field, RadioMenuFlyoutItem Item)> sortItems = new();
    private bool syncingTokenSelection;

    public event EventHandler<LibraryHubEntry>? AlbumOpened;
    public event EventHandler<StreamingHomeItem>? StreamingPlaylistOpened;

    // Raised by the menus' Show album and Show artist items (recent items and both streaming homes), with the item
    // the menu was opened on.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    public HomeStreamingViewModel Streaming { get; }

    internal HubHomePage(IContentHubHost viewModel, IPlayerSettings settings)
    {
        this.viewModel = viewModel;
        this.settings = settings;
        Streaming = new HomeStreamingViewModel(viewModel, new StreamingAuthService(() => XamlRoot), new UiDispatcher(DispatcherQueue));
        Streaming.AlbumOpened += (_, album) => AlbumOpened?.Invoke(this, album);
        Streaming.PlaylistOpened += (_, playlist) => StreamingPlaylistOpened?.Invoke(this, playlist);
        Streaming.PropertyChanged += OnStreamingPropertyChanged;
        InitializeComponent();
        foreach (var streamingHome in new[] { SpotifyHomeView, AppleMusicHomeView })
        {
            streamingHome.Host = viewModel;
            streamingHome.ShowAlbumRequested += (_, item) => ShowAlbumRequested?.Invoke(this, item);
            streamingHome.ShowArtistRequested += (_, item) => ShowArtistRequested?.Invoke(this, item);
        }

        OpenSplitButton.Flyout = BuildOpenMenu();
        SortButton.Flyout = BuildSortMenu();
        ViewButton.Flyout = BuildViewMenu();
        SyncSelectedToken();
        Loaded += (_, _) => Streaming.Subscribe();
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        LibraryHiddenStore.Changed += OnHiddenItemsChanged;
        Unloaded += (_, _) =>
        {
            Streaming.Unsubscribe();
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            LibraryHiddenStore.Changed -= OnHiddenItemsChanged;
        };
    }

    // Reloads the recent list each time the page is shown, so it always matches the store.
    public void Refresh()
    {
        Streaming.RefreshTokens();
        SyncSelectedToken();
        viewModel.RefreshRecentlyPlayed();
        RebuildCards();
    }

    private void OnStreamingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HomeStreamingViewModel.SelectedSource) or nameof(HomeStreamingViewModel.HasStreamingSources))
            SyncSelectedToken();
    }

    private void SyncSelectedToken()
    {
        var token = Streaming.CurrentToken;
        if (token is null || ReferenceEquals(SourceTokenView.SelectedItem, token)) return;
        syncingTokenSelection = true;
        try
        {
            SourceTokenView.SelectedItem = token;
        }
        finally
        {
            syncingTokenSelection = false;
        }
    }

    private void OnSourceTokenSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingTokenSelection) return;
        if (SourceTokenView.SelectedItem is HomeSourceToken token)
            Streaming.SelectedSource = token.Kind;
    }

    private void OnHiddenItemsChanged(object? sender, EventArgs e) => Refresh();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IContentHubHost.RecentlyPlayed) or nameof(IContentHubHost.HasRecentlyPlayed))
            RebuildCards();
    }

    private void RebuildCards()
    {
        cards.Clear();
        videoCards.Clear();
        foreach (var item in viewModel.RecentlyPlayed)
        {
            var card = CreateCard(item);
            cards.Add(card);
            if (item.IsVideo) videoCards.Add(card);
        }

        ApplySort();
        foreach (var card in cards) ApplyCardState(card);

        EmptyView.IsOpen = cards.Count == 0;
        ClearRecentButton.IsEnabled = cards.Count > 0;
    }

    // The store keeps recent items newest first, so Recent keeps that order. Title and Artist sort the cards.
    private void ApplySort()
    {
        IEnumerable<LibraryHubEntry> ordered = sortField switch
        {
            RecentSort.Title => cards.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase),
            RecentSort.Artist => cards.OrderBy(c => c.Artist, StringComparer.CurrentCultureIgnoreCase),
            _ => cards,
        };
        RecentList.ItemsSource = ordered.ToArray();
        SortByText.Text = SortLabel(sortField);
    }

    private LibraryHubEntry CreateCard(RecentlyPlayedItem item)
    {
        var entry = new LibraryHubEntry
        {
            Title = item.Title,
            Artist = item.Artist,
            Album = item.Album,
            Paths = new[] { item.Path },
        };
        entry.PlayCommand = new RelayCommand(() => viewModel.Run(() => viewModel.OpenRecentAsync(item)));
        entry.OpenCommand = new RelayCommand(() => viewModel.Run(() => viewModel.OpenRecentAsync(item)));
        return entry;
    }

    private void ApplyCardState(LibraryHubEntry entry)
    {
        entry.Card.SetSize(cardSize);
        entry.Card.ArtVisibility = showArt ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.PlaceholderVisibility = showArt && entry.Card.Cover is null ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.TitleVisibility = showTitle ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.DetailsVisibility = Visibility.Visible;
    }

    // Covers load as each card is realised. Video items use a frame from the file, audio items use album art.
    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;
        viewModel.Run(() => LoadCoverAsync(entry));
    }

    private async Task LoadCoverAsync(LibraryHubEntry entry)
    {
        var uri = videoCards.Contains(entry)
            ? await VideoThumbnailArtwork.LoadAsync(entry, settings.CacheVideoThumbnails)
            : await AlbumCardArtwork.LoadAsync(entry, settings.CacheAlbumArt);
        if (uri is null) return;

        LibraryHubController.ApplyCover(entry.Card, uri);
        ApplyCardState(entry);
    }

    private MenuFlyout BuildOpenMenu() => OpenMediaMenu.Create(viewModel);

    private MenuFlyout BuildSortMenu()
    {
        var flyout = new MenuFlyout();
        sortItems.Clear();
        foreach (var field in new[] { RecentSort.Recent, RecentSort.Title, RecentSort.Artist })
        {
            var item = CreateSortItem(field);
            sortItems.Add((field, item));
            flyout.Items.Add(item);
        }
        flyout.Opening += (_, _) => SyncSortMenu();
        return flyout;
    }

    private void SyncSortMenu()
    {
        foreach (var (field, item) in sortItems) item.IsChecked = field == sortField;
    }

    private static string SortLabel(RecentSort field) => field switch
    {
        RecentSort.Title => Strings.Get("Hub_Sort_Title"),
        RecentSort.Artist => Strings.Get("Hub_Sort_MainArtist"),
        _ => Strings.Get("Hub_Home_Sort_Recent"),
    };

    private RadioMenuFlyoutItem CreateSortItem(RecentSort field)
    {
        var item = new RadioMenuFlyoutItem { Text = SortLabel(field), GroupName = "HubHomeSort", IsChecked = field == sortField };
        item.Click += (_, _) =>
        {
            sortField = field;
            SyncSortMenu();
            ApplySort();
        };
        return item;
    }

    private MenuFlyout BuildViewMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_AlbumArt"), showArt, value => showArt = value, ApplyAllCards, () => showTitle));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Title"), showTitle, value => showTitle = value, ApplyAllCards, () => showArt));
        LibraryHubController.AddCardSizeOptions(flyout, () => cardSize, value => { cardSize = value; ApplyAllCards(); });
        return flyout;
    }

    private void ApplyAllCards()
    {
        foreach (var card in cards) ApplyCardState(card);
    }

    private void OnCardStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecentList is null) return;
        var horizontal = CardStyleSwitch.SelectedIndex == 1;
        RecentList.ItemTemplate = (DataTemplate)Application.Current.Resources[horizontal ? "SharedHorizontalAlbumCardTemplate" : "SharedAlbumCardTemplate"];
    }

    private void OnOpenClick(SplitButton sender, SplitButtonClickEventArgs args) => viewModel.OpenFilesCommand.Execute(null);

    private void OnClearRecentClick(object sender, RoutedEventArgs e) => viewModel.ClearRecentlyPlayed();

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry entry)
        {
            LibraryHubController.PrepareAlbumArt(sender as ListViewBase, entry);
            entry.OpenCommand?.Execute(null);
        }
    }

    private void OnRecentRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement { DataContext: LibraryHubEntry entry }) return;
        var kind = videoCards.Contains(entry) ? LibraryHubKind.Videos : LibraryHubKind.Songs;
        var recentItem = viewModel.RecentlyPlayed.FirstOrDefault(item => item.Path == entry.Paths[0]);
        Action? removeRecent = recentItem is null ? null : () => viewModel.RemoveRecentlyPlayed(recentItem);
        LibraryContextMenu.Show(e, RecentList, kind, viewModel,
            showAlbum: item => ShowAlbumRequested?.Invoke(this, item),
            showArtist: item => ShowArtistRequested?.Invoke(this, item),
            removeRecent);
    }
}
