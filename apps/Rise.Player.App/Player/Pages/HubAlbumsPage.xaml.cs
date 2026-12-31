using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Library;
using Rise.App.Player.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class HubAlbumsPage : UserControl, IHubEmptyAware, IHubPage, IHubScrolls
{
    // Raised when an album card is clicked; the host opens the album page.
    public event EventHandler<LibraryHubEntry>? AlbumOpened;

    // Raised by the album menu's Show artist item, with the album the menu was opened on.
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    // For whatever follows the page's scrolling, which another view does elsewhere or not at all.
    public event EventHandler? ScrollerChanged;
    bool IHubScrolls.IsCoverFlow => layouts.IsFlow;

    /// <summary>Makes the page of an album, to be shown below Cover Flow.</summary>
    internal Func<LibraryHubEntry, UserControl>? PageOf { get; set; }

    private readonly LibraryHubController hub;
    private readonly CardLayouts layouts;
    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private CancellationTokenSource? loadCts;
    private bool showArt = HubViews.IsOn("Albums.Art", true);
    private bool showTitle = HubViews.IsOn("Albums.Title", true);
    private bool showTrackCount = HubViews.IsOn("Albums.TrackCount", false);
    private bool showRuntime = HubViews.IsOn("Albums.Runtime", false);
    private bool showYear = HubViews.IsOn("Albums.Year", false);
    private bool showRating = HubViews.IsOn("Albums.Rating", false);
    private LibraryCardSize cardSize = HubViews.Get("Albums.Size", LibraryCardSize.Medium);

    public bool IsLibraryEmpty => hub.IsEmpty;
    public event EventHandler? EmptyStateChanged { add => hub.EmptyStateChanged += value; remove => hub.EmptyStateChanged -= value; }

    void IHubPage.Close() => hub.Close();

    internal HubAlbumsPage(IContentHubHost viewModel, IPlayerSettings settings)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        this.settings = settings;
        hub = new LibraryHubController(
            viewModel,
            LibraryHubKind.Albums,
            LibrarySortField.Title,
            this,
            Zoom,
            ZoomedInList,
            ZoomedOutList,
            CommandBar,
            IndexingRing,
            SortByText,
            emptyView: EmptyView,
            defaultGrouped: false);
        hub.EntriesRefreshed += OnEntriesRefreshed;
        ZoomedInList.ContainerContentChanging += OnAlbumContainerContentChanging;
        Unloaded += (_, _) => CancelLoads();
        hub.AttachFilter(FilterButton, FilterText, (Grid)Content);
        SortButton.Flyout = hub.BuildSortMenu(
            (Strings.Get("Hub_Sort_Title"), LibrarySortField.Title),
            (Strings.Get("Hub_Sort_MainArtist"), LibrarySortField.Artist),
            (Strings.Get("Hub_Sort_Genre"), LibrarySortField.Genre),
            (Strings.Get("Hub_Sort_NumberOfTracks"), LibrarySortField.TrackCount),
            (Strings.Get("Hub_Sort_ReleaseYear"), LibrarySortField.Year),
            (Strings.Get("Hub_Sort_DateAdded"), LibrarySortField.Created));
        ViewButton.Flyout = BuildViewMenu();
        HubViews.RestoreLayout(CardStyleSwitch, "Albums");
        layouts = hub.AttachLayouts(this, () => new CoverFlowItems(
            (DataTemplate)Application.Current.Resources["CoverFlowMusicTemplate"], (DataTemplate)Application.Current.Resources["CoverFlowMusicCaptionTemplate"], 1,
            async item =>
            {
                loadCts ??= new CancellationTokenSource();
                await LoadAlbumCoverAsync((LibraryHubEntry)item, loadCts.Token);
            },
            item => OpenAlbum((LibraryHubEntry)item, layouts!.CoverOf(item)),
            item => hub.PlayEntry((LibraryHubEntry)item),
            (item, anchor, point) => LibraryContextMenu.ShowEntry((LibraryHubEntry)item, anchor, point, LibraryHubKind.Albums, viewModel, MediaActions.All, null, album => ShowArtistRequested?.Invoke(this, album)),
            item => PageOf?.Invoke((LibraryHubEntry)item)));
        layouts.Size = cardSize;
        layouts.AddPageOption((PageMenu)ViewButton.Flyout, "Albums");
        layouts.Changed += (_, _) => ScrollerChanged?.Invoke(this, EventArgs.Empty);
        ApplyAllCards();
        UseLayout(HubViews.LayoutOf("Albums"));
    }

    private MenuFlyout BuildViewMenu()
    {
        var flyout = new PageMenu();

        var art = LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_AlbumArt"), showArt, value => HubViews.Set("Albums.Art", showArt = value), ApplyAllCards, () => showTitle);
        var title = LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Title"), showTitle, value => HubViews.Set("Albums.Title", showTitle = value), ApplyAllCards, () => showArt);
        flyout.Items.Add(art);
        flyout.Items.Add(title);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_NumberOfTracks"), showTrackCount, value => HubViews.Set("Albums.TrackCount", showTrackCount = value), ApplyAllCards));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Runtime"), showRuntime, value => HubViews.Set("Albums.Runtime", showRuntime = value), ApplyAllCards));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_ReleaseYear"), showYear, value => HubViews.Set("Albums.Year", showYear = value), ApplyAllCards));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Rating"), showRating, value => HubViews.Set("Albums.Rating", showRating = value), ApplyAllCards));
        LibraryHubController.AddCardSizeOptions(flyout, () => cardSize, value => { HubViews.Set("Albums.Size", layouts.Size = cardSize = value); ApplyAllCards(); });
        return flyout;
    }

    private void OnCardStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HubViews.KeepLayout(CardStyleSwitch, "Albums") is { } layout) UseLayout(layout);
    }

    private void UseLayout(CardLayout layout)
    {
        if (layout != CardLayout.CoverFlow)
            ZoomedInList.ItemTemplate = (DataTemplate)Application.Current.Resources[layout == CardLayout.Horizontal ? "SharedHorizontalAlbumCardTemplate" : "SharedAlbumCardTemplate"];
        layouts.Use(layout);
    }

    private void ApplyAllCards()
    {
        foreach (var entry in hub.Entries) ApplyCardState(entry);
    }

    // Sets which card parts are visible for one album, from the View menu state.
    private void ApplyCardState(LibraryHubEntry entry)
    {
        entry.Card.SetSize(cardSize);
        entry.Card.ArtVisibility = showArt ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.PlaceholderVisibility = showArt && entry.Card.Cover is null ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.TitleVisibility = showTitle ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.TrackCountVisibility = showTrackCount ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.RuntimeVisibility = showRuntime ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.YearVisibility = showYear ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.RatingVisibility = showRating ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.DetailsVisibility = Visibility.Visible;
    }

    private void OnEntriesRefreshed(object? sender, System.EventArgs e)
    {
        CancelLoads();
        foreach (var entry in hub.Entries)
        {
            Attach(entry);
            ApplyCardState(entry);
        }
    }

    private void Attach(LibraryHubEntry entry) =>
        LibraryHubController.AttachCommands(entry, hub.PlayEntry, e => AlbumOpened?.Invoke(this, e));

    // Covers load for each album as its card is realised, so only visible albums decode art.
    private void OnAlbumContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;

        Attach(entry);
        if (entry.Card.ArtLoaded) return;
        loadCts ??= new CancellationTokenSource();
        var (container, token) = (args.ItemContainer, loadCts.Token);
        viewModel.Run(async () =>
        {
            if (await LibraryHubController.StaysAsync(sender, container, entry)) await LoadAlbumCoverAsync(entry, token);
        });
    }

    // Cancelled when the page unloads or the list is rebuilt, so a stale load never writes to a recycled card.
    private async Task LoadAlbumCoverAsync(LibraryHubEntry entry, CancellationToken ct)
    {
        var uri = await AlbumCardArtwork.LoadAsync(entry, settings.CacheAlbumArt).WaitAsync(ct);
        if (uri is null || ct.IsCancellationRequested) return;

        LibraryHubController.ApplyCover(entry.Card, uri);
        ApplyCardState(entry);
    }

    private void CancelLoads()
    {
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
    }

    private void OnShuffleClick(object sender, RoutedEventArgs e) => hub.ShuffleAll();

    private void OnPlayAllClick(object sender, RoutedEventArgs e) => hub.PlayAll();

    private void OnAddFolderClick(object sender, RoutedEventArgs e) => viewModel.AddFolderCommand.Execute(null);

    internal bool TryStartBackAlbumArt(LibraryHubEntry album)
    {
        if (!layouts.IsFlow) return LibraryHubController.TryStartBackAlbumArt(ZoomedInList, album);
        layouts.GoTo(album);
        if (!LibraryHubController.TryStartBackAlbumArt(layouts.CoverOf(album))) return false;
        layouts.AwaitCover();
        return true;
    }

    private void OpenAlbum(LibraryHubEntry entry, UIElement? cover)
    {
        if (cover is not null) LibraryHubController.PrepareAlbumArt(cover);
        AlbumOpened?.Invoke(this, entry);
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry entry)
        {
            LibraryHubController.PrepareAlbumArt(sender as ListViewBase, entry);
            AlbumOpened?.Invoke(this, entry);
        }
    }

    private void OnItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        hub.ShowContextMenu(e, ZoomedInList, LibraryHubKind.Albums, null, album => ShowArtistRequested?.Invoke(this, album));
    }
}


