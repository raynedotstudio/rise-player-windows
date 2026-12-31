using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.Library;
using Rise.App.Player.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class HubVideosPage : UserControl, IHubEmptyAware, IHubPage, IHubScrolls
{
    // For whatever follows the page's scrolling, which another view does elsewhere or not at all.
    public event EventHandler? ScrollerChanged;
    bool IHubScrolls.IsCoverFlow => layouts.IsFlow;

    private readonly LibraryHubController hub;
    private readonly CardLayouts layouts;
    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings settings;
    private bool showThumbnail = HubViews.IsOn("Videos.Thumbnail", true);
    private bool showTitle = HubViews.IsOn("Videos.Title", true);
    private bool showDuration = HubViews.IsOn("Videos.Duration", true);
    private LibraryCardSize cardSize = HubViews.Get("Videos.Size", LibraryCardSize.Small);

    public bool IsLibraryEmpty => hub.IsEmpty;
    public event EventHandler? EmptyStateChanged { add => hub.EmptyStateChanged += value; remove => hub.EmptyStateChanged -= value; }

    void IHubPage.Close() => hub.Close();

    internal HubVideosPage(IContentHubHost viewModel, IPlayerSettings settings)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        this.settings = settings;
        hub = new LibraryHubController(
            viewModel,
            LibraryHubKind.Videos,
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
        hub.AttachFilter(FilterButton, FilterText, (Grid)Content);
        SortButton.Flyout = hub.BuildSortMenu(
            (Strings.Get("Hub_Sort_Name"), LibrarySortField.Title),
            (Strings.Get("Hub_Sort_DateCreated"), LibrarySortField.Created),
            (Strings.Get("Hub_Sort_DateModified"), LibrarySortField.Modified),
            (Strings.Get("Hub_Sort_Length"), LibrarySortField.Length));
        ViewButton.Flyout = BuildViewMenu();
        HubViews.RestoreLayout(CardStyleSwitch, "Videos");
        layouts = hub.AttachLayouts(this, () => new CoverFlowItems(
            (DataTemplate)Application.Current.Resources["CoverFlowVideoTemplate"], (DataTemplate)Application.Current.Resources["CoverFlowVideoCaptionTemplate"], 16 / 9d,
            item => ((LibraryHubEntry)item).Card.ArtLoaded ? Task.CompletedTask : LoadThumbnailAsync((LibraryHubEntry)item),
            item => hub.PlayEntry((LibraryHubEntry)item),
            item => hub.PlayEntry((LibraryHubEntry)item),
            (item, anchor, point) => LibraryContextMenu.ShowEntry((LibraryHubEntry)item, anchor, point, LibraryHubKind.Videos, viewModel, MediaActions.All, null, null)));
        layouts.Size = cardSize;
        layouts.Changed += (_, _) => ScrollerChanged?.Invoke(this, EventArgs.Empty);
        ApplyAllCards();
        UseLayout(HubViews.LayoutOf("Videos"));
        hub.EntriesRefreshed += (_, _) => ApplyAllCards();
        ZoomedInList.ContainerContentChanging += OnVideoContainerContentChanging;
    }

    private MenuFlyout BuildViewMenu()
    {
        var flyout = new PageMenu();
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Thumbnail"), showThumbnail, value => HubViews.Set("Videos.Thumbnail", showThumbnail = value), ApplyAllCards));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Title"), showTitle, value => HubViews.Set("Videos.Title", showTitle = value), ApplyAllCards));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Duration"), showDuration, value => HubViews.Set("Videos.Duration", showDuration = value), ApplyAllCards));
        LibraryHubController.AddCardSizeOptions(flyout, () => cardSize, value => { HubViews.Set("Videos.Size", layouts.Size = cardSize = value); ApplyAllCards(); });
        return flyout;
    }

    private void OnCardStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HubViews.KeepLayout(CardStyleSwitch, "Videos") is { } layout) UseLayout(layout);
    }

    private void UseLayout(CardLayout layout)
    {
        if (layout != CardLayout.CoverFlow)
            ZoomedInList.ItemTemplate = (DataTemplate)Application.Current.Resources[layout == CardLayout.Horizontal ? "SharedHorizontalVideoCardTemplate" : "SharedWideVideoCardTemplate"];
        layouts.Use(layout);
    }

    private void ApplyAllCards()
    {
        foreach (var entry in hub.Entries) ApplyCardState(entry);
    }

    private void ApplyCardState(LibraryHubEntry entry)
    {
        entry.Card.SetSize(cardSize);
        entry.Card.ArtVisibility = showThumbnail && entry.Card.Cover is not null ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.PlaceholderVisibility = showThumbnail && entry.Card.Cover is null ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.TitleVisibility = showTitle ? Visibility.Visible : Visibility.Collapsed;
        entry.Card.RuntimeVisibility = showDuration ? Visibility.Visible : Visibility.Collapsed;
    }

    // Thumbnails load as each card is realised, so only visible videos request one.
    private void OnVideoContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;
        ApplyCardState(entry);
        if (showThumbnail && !entry.Card.ArtLoaded) _ = LoadThumbnailAsync(entry);
    }

    // A missing thumbnail leaves the placeholder in place, so failures here are logged rather than shown.
    private async Task LoadThumbnailAsync(LibraryHubEntry entry)
    {
        entry.Card.ArtLoaded = true;
        try
        {
            var uri = await VideoThumbnailArtwork.LoadAsync(entry, settings.CacheVideoThumbnails);
            if (uri is null) return;

            LibraryHubController.ApplyCover(entry.Card, uri, decodeWidth: 300);
            entry.Card.ArtVisibility = showThumbnail ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private void OnPlayAllClick(object sender, RoutedEventArgs e) => hub.PlayAll();

    private void OnItemRightTapped(object sender, RightTappedRoutedEventArgs e) =>
        hub.ShowContextMenu(e, ZoomedInList, LibraryHubKind.Videos, null, null);

    private void OnAddFolderClick(object sender, RoutedEventArgs e) => viewModel.AddFolderCommand.Execute(null);

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry entry) hub.PlayEntry(entry);
    }
}
