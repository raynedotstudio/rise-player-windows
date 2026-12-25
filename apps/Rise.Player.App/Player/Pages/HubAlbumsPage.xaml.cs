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
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class HubAlbumsPage : UserControl, IHubEmptyAware
{
    // Raised when an album card is clicked; the host opens the album page.
    public event EventHandler<LibraryHubEntry>? AlbumOpened;

    // Raised by the album menu's Show artist item, with the album the menu was opened on.
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    private readonly LibraryHubController hub;
    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private CancellationTokenSource? loadCts;
    private bool showArt = true;
    private bool showTitle = true;
    private bool showTrackCount;
    private bool showRuntime;
    private bool showYear;
    private bool showRating;
    private bool horizontalCards;
    private LibraryCardSize cardSize = LibraryCardSize.Medium;

    public bool IsLibraryEmpty => hub.IsEmpty;
    public event EventHandler? EmptyStateChanged { add => hub.EmptyStateChanged += value; remove => hub.EmptyStateChanged -= value; }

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
    }

    private MenuFlyout BuildViewMenu()
    {
        var flyout = new MenuFlyout();

        var art = LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_AlbumArt"), showArt, value => showArt = value, ApplyAllCards, () => showTitle);
        var title = LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Title"), showTitle, value => showTitle = value, ApplyAllCards, () => showArt);
        flyout.Items.Add(art);
        flyout.Items.Add(title);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_NumberOfTracks"), showTrackCount, value => showTrackCount = value, ApplyAllCards));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Runtime"), showRuntime, value => showRuntime = value, ApplyAllCards));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_ReleaseYear"), showYear, value => showYear = value, ApplyAllCards));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Rating"), showRating, value => showRating = value, ApplyAllCards));
        LibraryHubController.AddCardSizeOptions(flyout, () => cardSize, value => { cardSize = value; ApplyAllCards(); });
        return flyout;
    }

    // Switches the album card layout. Horizontal cards are a row with art on the left and details beside it.
    private void SetHorizontalCards(bool value)
    {
        horizontalCards = value;
        ZoomedInList.ItemTemplate = (DataTemplate)Application.Current.Resources[value ? "SharedHorizontalAlbumCardTemplate" : "SharedAlbumCardTemplate"];
    }

    // The segmented control raises SelectionChanged while it is loading, so ignore calls before the list exists.
    private void OnCardStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ZoomedInList is null) return;
        SetHorizontalCards(CardStyleSwitch.SelectedIndex == 1);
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
        if (args.InRecycleQueue || !LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;

        Attach(entry);
        if (entry.Card.ArtLoaded) return;
        loadCts ??= new CancellationTokenSource();
        viewModel.Run(() => LoadAlbumCoverAsync(entry, loadCts.Token));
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

    internal bool TryStartBackAlbumArt(LibraryHubEntry album) =>
        LibraryHubController.TryStartBackAlbumArt(ZoomedInList, album);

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


