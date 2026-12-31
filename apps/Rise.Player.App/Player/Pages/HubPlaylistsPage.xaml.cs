using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library;

namespace Rise.App.Player;

/// <summary>A playlist on the Playlists page: one saved in the app, or one in a streaming service's library.</summary>
public sealed class PlaylistCard
{
    public PlaylistCard(PlaylistSummary summary)
    {
        Playlist = summary.Playlist;
        Name = summary.Name;
        IsFavourites = PlaylistStore.Instance.IsFavourites(summary.Playlist);
        TrackCountText = summary.TrackCount == 1
            ? Strings.Get("Playlists_TrackCount_One.Text")
            : Strings.Format("Playlists_TrackCount_Many.Text", summary.TrackCount);
        RuntimeText = LibraryHubRules.RuntimeLabel(summary.Duration);
    }

    // The service lists its playlists without saying how many songs each has.
    internal PlaylistCard(StreamingHomeItem streamed, LibraryHubEntry entry)
    {
        Streamed = streamed;
        Entry = entry;
        Name = streamed.Title;
        TrackCountText = StreamingProviderNames.Of(streamed.Provider);
        RuntimeText = string.Empty;
        Source = LibraryHubEntries.SourceOfProvider(streamed.Provider);
        if (Uri.TryCreate(streamed.ArtworkUrl, UriKind.Absolute, out var cover)) Cover = LibraryHubController.ToBitmap(cover, 224);
    }

    /// <summary>The saved playlist; null for a streaming service's.</summary>
    public SavedPlaylist? Playlist { get; }

    /// <summary>The streaming service's playlist; null for a saved one.</summary>
    internal StreamingHomeItem? Streamed { get; }

    /// <summary>What a streaming playlist's menu acts on.</summary>
    internal LibraryHubEntry? Entry { get; }

    public string Name { get; }

    internal bool IsFavourites { get; }

    public string TrackCountText { get; }

    public string RuntimeText { get; }

    public LibraryItemSource Source { get; } = LibraryItemSource.Local;

    /// <summary>The service's own picture. A saved playlist's is made by its cover view instead.</summary>
    public ImageSource? Cover { get; }

    // What a screen reader reads out for the card.
    public override string ToString() => Name;
}

/// <summary>Playlists under one header.</summary>
[WinRT.GeneratedBindableCustomProperty]
public sealed partial class PlaylistGroup(string key, IEnumerable<PlaylistCard> cards) : List<PlaylistCard>(cards)
{
    public string Key { get; } = key;
}

public sealed partial class HubPlaylistsPage : UserControl, IHubEmptyAware, IHubPage, IHubScrolls
{
    private readonly IContentHubHost viewModel;
    private IReadOnlyList<PlaylistCard> savedCards = [];
    private IReadOnlyList<PlaylistCard> streamedCards = [];
    // Set until the service has answered, so the page does not say it is empty and then fill up.
    private bool awaitingStreamed = true;
    private CancellationTokenSource? streamedCts;
    private bool sortDescending = HubViews.IsOn("Playlists.Descending", false);
    private LibraryGrouping grouping = HubViews.Get("Playlists.Group", LibraryGrouping.None);
    private bool groupsDescend = HubViews.IsOn("Playlists.GroupDescending", false);
    private RadioMenuFlyoutItem? groupAscendingItem;
    private RadioMenuFlyoutItem? groupDescendingItem;
    private readonly Dictionary<LibraryGrouping, RadioMenuFlyoutItem> groupItems = new();
    private readonly ContentUnavailableView noMatches;
    private readonly CardLayouts layouts;

    /// <summary>Makes the page of a playlist, to be shown below Cover Flow.</summary>
    internal Func<PlaylistCard, UserControl?>? PageOf { get; set; }

    private bool isEmpty = true;
    private RadioMenuFlyoutItem? ascendingSortItem;
    private RadioMenuFlyoutItem? descendingSortItem;

    public bool IsLibraryEmpty => isEmpty;
    public event EventHandler? EmptyStateChanged;

    // For whatever follows the page's scrolling, which another view does elsewhere or not at all.
    public event EventHandler? ScrollerChanged;
    bool IHubScrolls.IsCoverFlow => layouts.IsFlow;

    public HubPlaylistsPage(IContentHubHost viewModel)
    {
        InitializeComponent();
        this.viewModel = viewModel;
        // A button holding an icon and a text has no name of its own for a screen reader.
        AutomationProperties.SetName(NewPlaylistButton, Strings.Get("Playlists_New.Text"));
        AutomationProperties.SetName(EmptyNewPlaylistButton, Strings.Get("Playlists_New.Text"));
        AutomationProperties.SetName(ImportButton, Strings.Get("Playlists_Import.Text"));
        SortButton.Flyout = BuildSortMenu();
        var filterMenu = new PageMenu();
        filterMenu.Preparing += () => FillFilterMenu(filterMenu.Items);
        FilterButton.Flyout = filterMenu;
        noMatches = LibraryFilterMenu.AddNoMatchesView((Grid)Content, 2, ClearFilter);
        SortByText.Text = Strings.Get(sortDescending ? "Hub_Sort_Descending" : "Hub_Sort_Ascending");
        HubViews.RestoreLayout(CardStyleSwitch, "Playlists");
        layouts = new CardLayouts(this, PlaylistGrid, PlaylistGrid, () => new CoverFlowItems(
            (DataTemplate)Application.Current.Resources["CoverFlowPlaylistTemplate"], (DataTemplate)Application.Current.Resources["CoverFlowPlaylistCaptionTemplate"], 1,
            _ => Task.CompletedTask,
            item => Open((PlaylistCard)item),
            item => Play((PlaylistCard)item),
            (item, anchor, point) => ShowMenu((PlaylistCard)item, anchor, point),
            item => PageOf?.Invoke((PlaylistCard)item)));
        var viewMenu = new PageMenu();
        ViewButton.Flyout = viewMenu;
        layouts.AddPageOption(viewMenu, "Playlists");
        layouts.Changed += (_, _) => ScrollerChanged?.Invoke(this, EventArgs.Empty);
        UseLayout(HubViews.LayoutOf("Playlists"));
        viewModel.SavedPlaylistsChanged += OnSavedPlaylistsChanged;
        Loaded += (_, _) =>
        {
            StreamingLibraryStore.Changed += OnStreamingLibraryChanged;
            LibrarySourceFilterStore.Changed += OnFilterChanged;
            FavouritesStore.Changed += OnFavouritesChanged;
            viewModel.Run(RefreshAsync);
            viewModel.Run(RefreshStreamedAsync);
        };
        Unloaded += (_, _) =>
        {
            StreamingLibraryStore.Changed -= OnStreamingLibraryChanged;
            LibrarySourceFilterStore.Changed -= OnFilterChanged;
            FavouritesStore.Changed -= OnFavouritesChanged;
            streamedCts?.Cancel();
        };
    }

    void IHubPage.Close() => viewModel.SavedPlaylistsChanged -= OnSavedPlaylistsChanged;

    private void OnSavedPlaylistsChanged() => DispatcherQueue.TryEnqueue(() => viewModel.Run(RefreshAsync));

    // Raised when signing in or out changes what the streaming library holds.
    private void OnStreamingLibraryChanged(object? sender, EventArgs e) => viewModel.Run(RefreshStreamedAsync);

    private void OnFilterChanged(object? sender, EventArgs e) => ShowCards();

    private void OnFavouritesChanged(object? sender, EventArgs e) => viewModel.Run(RefreshAsync);

    // Raised when a playlist row is opened, so the window can show its details.
    public event EventHandler<SavedPlaylist>? PlaylistOpened;

    public event EventHandler<StreamingHomeItem>? StreamingPlaylistOpened;

    private async Task RefreshAsync()
    {
        savedCards = (await viewModel.LoadPlaylistSummariesAsync()).Select(summary => new PlaylistCard(summary)).ToArray();
        ShowCards();
    }

    // The playlists in the listener's library on a streaming service are shown among their own.
    private async Task RefreshStreamedAsync()
    {
        streamedCts?.Cancel();
        var cts = streamedCts = new CancellationTokenSource();
        try
        {
            // Both the question and the sign-in are answered from disk.
            var wanted = await Task.Run(() => StreamingLibraryStore.HasService);
            var playlists = wanted ? await StreamingShell.Client.LibraryPlaylistsAsync(cts.Token) : [];
            if (cts.IsCancellationRequested) return;
            // Without an answer the ones already shown stay.
            if (playlists is not null)
                streamedCards = playlists.Select(playlist => new PlaylistCard(playlist,
                    StreamingCardFactory.Create(playlist, LibraryCardSize.Medium, item => StreamingCardFactory.Play(viewModel, item)))).ToArray();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        awaitingStreamed = false;
        ShowCards();
    }

    private void ShowCards()
    {
        FilterButton.Visibility = (streamedCards.Count > 0).ToVisibility();
        FilterText.Text = Source == LibrarySourceFilter.All ? Strings.Get("Hub_Filter_None") : LibraryFilterMenu.SourceText(Source);
        var all = Source switch
        {
            LibrarySourceFilter.All => savedCards.Concat(streamedCards),
            LibrarySourceFilter.Local => savedCards,
            var one => streamedCards.Where(card => LibrarySourceFilterStore.Of(card.Streamed!.Provider) == one),
        };
        // The favourites are first whichever way the rest go.
        var shown = all.ToArray();
        var favourites = Enumerable.Range(0, shown.Length).Where(at => shown[at].IsFavourites).ToArray();
        var cards = LibraryPages.ByName(shown.Select(card => card.Name), sortDescending, favourites).Select(at => shown[at]).ToArray();
        var groups = Grouping switch
        {
            LibraryGrouping.Title => InGroups(cards, LibraryPages.GroupByTitle([.. cards.Select(card => card.Name)], groupsDescend).Groups, key => key.GetString()!),
            LibraryGrouping.Source => InGroups(cards, LibraryPages.Group([.. cards.Select(card => (long)card.Source)], CoreCall.NameOf(Grouping), LibraryHubKind.Songs, groupsDescend),
                key => LibraryGroups.SourceKey((LibraryItemSource)key.GetInt32())),
            _ => null,
        };
        var starts = new List<(int First, string Name)>();
        foreach (var group in groups ?? []) starts.Add((starts.Count == 0 ? 0 : starts[^1].First + groups![starts.Count - 1].Count, group.Key));
        layouts.Show(groups is null ? cards : new CollectionViewSource { IsSourceGrouped = true, Source = groups }.View,
            groups is null ? cards : groups.SelectMany(group => group).ToArray(), starts, keepPlace: true);
        var isFilteredOut = cards.Length == 0 && savedCards.Count + streamedCards.Count > 0;
        noMatches.IsOpen = isFilteredOut;
        if (cards.Length == 0 && awaitingStreamed) return;
        var empty = cards.Length == 0 && !isFilteredOut;
        CommandBar.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        layouts.IsShown = cards.Length > 0;
        EmptyView.IsOpen = empty;
        if (isEmpty != empty)
        {
            isEmpty = empty;
            EmptyStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static List<PlaylistGroup> InGroups(PlaylistCard[] cards, RowGroup[] groups, Func<JsonElement, string> name) =>
        groups.Select(group => new PlaylistGroup(name(group.Key), group.Rows.Select(row => cards[row]))).Where(group => group.Count > 0).ToList();

    // The library pages' own source filter. It can only leave out playlists while a service has some.
    private LibrarySourceFilter Source => streamedCards.Count == 0 ? LibrarySourceFilter.All : LibrarySourceFilterStore.Effective;

    private LibraryGrouping Grouping => grouping == LibraryGrouping.Source && streamedCards.Count == 0 ? LibraryGrouping.None : grouping;

    private void FillFilterMenu(IList<MenuFlyoutItemBase> items)
    {
        items.Clear();
        if (LibraryFilterMenu.SourceSubMenu() is { } source) items.Add(source);
        items.Add(new MenuFlyoutSeparator());
        var clear = MenuIcons.Item(Strings.Get("Hub_Filter_Clear"), Icons.ClearFilter, ClearFilter);
        clear.IsEnabled = Source != LibrarySourceFilter.All;
        items.Add(clear);
    }

    private void ClearFilter() => LibrarySourceFilterStore.Set(LibrarySourceFilter.All);

    private void OnNewPlaylistClick(object sender, RoutedEventArgs e) =>
        viewModel.Run(() => NewPlaylistDialog.CreateAsync(XamlRoot, viewModel));

    private void OnCardStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HubViews.KeepLayout(CardStyleSwitch, "Playlists") is { } layout) UseLayout(layout);
    }

    private void UseLayout(CardLayout layout)
    {
        if (layout != CardLayout.CoverFlow)
            PlaylistGrid.ItemTemplate = (DataTemplate)Application.Current.Resources[layout == CardLayout.Horizontal ? "SharedHorizontalPlaylistCardTemplate" : "SharedPlaylistCardTemplate"];
        layouts.Use(layout);
        // All there is to choose is about Cover Flow.
        ViewButton.Visibility = layouts.IsFlow.ToVisibility();
    }

    private MenuFlyout BuildSortMenu()
    {
        var flyout = new PageMenu();
        ascendingSortItem = new RadioMenuFlyoutItem { Text = Strings.Get("Hub_Sort_Ascending"), GroupName = "PlaylistSortDirection", IsChecked = !sortDescending };
        ascendingSortItem.Click += (_, _) => SetSortDescending(false);
        descendingSortItem = new RadioMenuFlyoutItem { Text = Strings.Get("Hub_Sort_Descending"), GroupName = "PlaylistSortDirection", IsChecked = sortDescending };
        descendingSortItem.Click += (_, _) => SetSortDescending(true);
        flyout.Items.Add(ascendingSortItem);
        flyout.Items.Add(descendingSortItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        var groupBy = new MenuFlyoutSubItem { Text = Strings.Get("Hub_GroupBy") };
        foreach (var (by, text) in new[] { (LibraryGrouping.None, "Hub_GroupBy_None"), (LibraryGrouping.Title, "Hub_Sort_Name"), (LibraryGrouping.Source, "Hub_Source") })
        {
            var item = new RadioMenuFlyoutItem { Text = Strings.Get(text), GroupName = "PlaylistGroupBy", IsChecked = by == grouping };
            item.Click += (_, _) => { HubViews.Set("Playlists.Group", grouping = by); ShowCards(); };
            groupBy.Items.Add(item);
            groupItems[by] = item;
        }
        groupBy.Items.Add(new MenuFlyoutSeparator());
        groupAscendingItem = Direction("Hub_Sort_Ascending", false);
        groupDescendingItem = Direction("Hub_Sort_Descending", true);
        flyout.Items.Add(groupBy);
        flyout.Preparing += SyncSortMenu;
        return flyout;

        RadioMenuFlyoutItem Direction(string text, bool isDescending)
        {
            var item = new RadioMenuFlyoutItem { Text = Strings.Get(text), GroupName = "PlaylistGroupDirection", IsChecked = groupsDescend == isDescending };
            item.Click += (_, _) => { HubViews.Set("Playlists.GroupDescending", groupsDescend = isDescending); ShowCards(); };
            groupBy.Items.Add(item);
            return item;
        }
    }

    private void SyncSortMenu()
    {
        if (ascendingSortItem is not null) ascendingSortItem.IsChecked = !sortDescending;
        if (descendingSortItem is not null) descendingSortItem.IsChecked = sortDescending;
        foreach (var (by, item) in groupItems) item.IsChecked = by == Grouping;
        if (groupAscendingItem is not null) (groupAscendingItem.IsChecked, groupAscendingItem.IsEnabled) = (!groupsDescend, Grouping != LibraryGrouping.None);
        if (groupDescendingItem is not null) (groupDescendingItem.IsChecked, groupDescendingItem.IsEnabled) = (groupsDescend, Grouping != LibraryGrouping.None);
        groupItems[LibraryGrouping.Source].Visibility = (streamedCards.Count > 0).ToVisibility();
    }

    private void SetSortDescending(bool value)
    {
        sortDescending = value;
        HubViews.Set("Playlists.Descending", value);
        SyncSortMenu();
        SortByText.Text = Strings.Get(value ? "Hub_Sort_Descending" : "Hub_Sort_Ascending");
        ShowCards();
    }

    private void OnImportClick(object sender, RoutedEventArgs e) => viewModel.Run(async () =>
    {
        var path = await viewModel.PickPlaylistToImportAsync();
        if (path is not null) await viewModel.ImportPlaylistAsync(path);
    });

    private void OnPlaylistClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PlaylistCard card) Open(card);
    }

    private void Open(PlaylistCard card)
    {
        if (card.Playlist is { } saved) PlaylistOpened?.Invoke(this, saved);
        else if (card.Streamed is { } streamed) StreamingPlaylistOpened?.Invoke(this, streamed);
    }

    private void OnPlaylistRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (FindCard(e.OriginalSource) is not { } card) return;
        if (card.Entry is not null) e.Handled = true;
        ShowMenu(card, PlaylistGrid, e.GetPosition(PlaylistGrid));
    }

    private void Play(PlaylistCard card)
    {
        if (card.Playlist is { } saved) viewModel.Run(() => PlayAsync(saved));
        else card.Entry?.PlayCommand?.Execute(null);
    }

    // Remove only forgets the reference. The playlist file stays on disk.
    private void ShowMenu(PlaylistCard card, UIElement anchor, Windows.Foundation.Point position)
    {
        if (card.Entry is { Paths.Count: > 0 } streamed && StreamingCardFactory.MenuTargetFor(streamed) is { } target)
        {
            LibraryContextMenu.ShowEntry(streamed, anchor, position, target.Kind, viewModel, target.Limit, showAlbum: null, showArtist: null);
            return;
        }
        if (card.Playlist is not { } playlist) return;

        var flyout = new MenuFlyout();
        flyout.Items.Add(Item(Strings.Get("Menu_Play.Text"), Icons.Play, () => viewModel.Run(() => PlayAsync(playlist))));
        flyout.Items.Add(Item(Strings.Get("Menu_Queue.Text"), Icons.Queue, () => viewModel.Run(() => QueueAsync(playlist))));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item(Strings.Get("Menu_ChangeCover.Text"), Icons.Cover, () => viewModel.Run(() => ChangeCoverAsync(playlist))));
        if (!string.IsNullOrWhiteSpace(playlist.CoverPath))
            flyout.Items.Add(Item(Strings.Get("Menu_RemoveCover.Text"), Icons.Delete, () => viewModel.Run(() => viewModel.SetPlaylistCoverAsync(playlist, null))));
        flyout.Items.Add(Item(Strings.Get("Menu_EditDescription.Text"), Icons.Info, () => viewModel.Run(() => EditDescriptionAsync(playlist))));
        flyout.Items.Add(Item(Strings.Get("Menu_RenamePlaylist.Text"), Icons.Rename, () => viewModel.Run(() => RenameAsync(playlist))));
        flyout.Items.Add(Item(Strings.Get("Menu_ExportPlaylist.Text"), Icons.Export, () => viewModel.Run(() => ExportAsync(playlist))));
        if (!card.IsFavourites)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(Item(Strings.Get("Menu_RemovePlaylist.Text"), Icons.Delete, () => viewModel.RemoveSavedPlaylist(playlist)));
        }
        flyout.ShowAt(anchor, new FlyoutShowOptions { Position = position });
    }

    private async Task ChangeCoverAsync(SavedPlaylist playlist)
    {
        if (await viewModel.PickPlaylistCoverAsync() is { } picked) await viewModel.SetPlaylistCoverAsync(playlist, picked);
    }

    private async Task EditDescriptionAsync(SavedPlaylist playlist)
    {
        if (await PlaylistDescriptionDialog.ShowAsync(XamlRoot, playlist.Description) is { } description)
            await viewModel.SetPlaylistDescriptionAsync(playlist, description);
    }

    private async Task RenameAsync(SavedPlaylist playlist)
    {
        var name = await PlaylistNameDialog.ShowAsync(XamlRoot, Strings.Get("Playlists_RenameTitle.Text"), Strings.Get("Playlists_RenameConfirm.Text"), playlist.Name);
        if (name is not null && name != playlist.Name) viewModel.RenameSavedPlaylist(playlist, name);
    }

    private async Task ExportAsync(SavedPlaylist playlist)
    {
        var path = await viewModel.PickPlaylistSaveLocationAsync(playlist.Name);
        if (path is not null) await viewModel.ExportPlaylistAsync(playlist, path);
    }

    private async Task PlayAsync(SavedPlaylist playlist)
    {
        var paths = await viewModel.LoadPlaylistEntriesAsync(playlist);
        if (paths.Count > 0) await viewModel.OpenAsync(paths, scanFolder: false);
    }

    private async Task QueueAsync(SavedPlaylist playlist)
    {
        var paths = await viewModel.LoadPlaylistEntriesAsync(playlist);
        if (paths.Count > 0) viewModel.EnqueuePaths(paths, playNext: false);
    }

    private static PlaylistCard? FindCard(object? source)
    {
        for (var current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { DataContext: PlaylistCard card }) return card;
        }
        return null;
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action onClick) => MenuIcons.Item(text, glyph, onClick);
}
