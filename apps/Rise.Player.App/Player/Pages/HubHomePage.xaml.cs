using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
    private readonly ObservableCollection<LibraryHubEntry> shownCards = new();
    private IReadOnlyList<RecentlyPlayedItem> shownItems = [];
    private bool hasCards;
    private bool showArt = HubViews.IsOn("Home.Art", true);
    private bool showTitle = HubViews.IsOn("Home.Title", true);
    private RecentSort sortField = HubViews.Get("Home.Sort", RecentSort.Recent);
    private LibraryCardSize cardSize = HubViews.Get("Home.Size", LibraryCardSize.Medium);
    private readonly List<(RecentSort Field, RadioMenuFlyoutItem Item)> sortItems = new();

    // Raised by the menus' Show album and Show artist items, with the item the menu was opened on.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    internal HubHomePage(IContentHubHost viewModel, IPlayerSettings settings)
    {
        this.viewModel = viewModel;
        this.settings = settings;
        InitializeComponent();
        RecentList.ItemsSource = shownCards;
        OpenSplitButton.Flyout = BuildOpenMenu();
        SortButton.Flyout = BuildSortMenu();
        ViewButton.Flyout = BuildViewMenu();
        HubViews.RestoreLayout(CardStyleSwitch, "Home");
        // The page is kept and shown again, so it listens each time it comes back.
        Loaded += (_, _) =>
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            LibraryHiddenStore.Changed -= OnHiddenItemsChanged;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            LibraryHiddenStore.Changed += OnHiddenItemsChanged;
        };
        Unloaded += (_, _) =>
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            LibraryHiddenStore.Changed -= OnHiddenItemsChanged;
        };
    }

    // Reloads the recent list each time the page is shown, so it always matches the store.
    public void Refresh()
    {
        viewModel.RefreshRecentlyPlayed();
        RebuildCards();
    }

    private void OnHiddenItemsChanged(object? sender, EventArgs e) => Refresh();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IContentHubHost.RecentlyPlayed) or nameof(IContentHubHost.HasRecentlyPlayed))
            RebuildCards();
    }

    // Each change of song comes here. Cards that stay the same are kept, as making them and their covers again is slow.
    private void RebuildCards()
    {
        var items = viewModel.RecentlyPlayed;
        if (hasCards && ReferenceEquals(items, shownItems)) return;
        // A file on this computer can have been given another cover, so its card is always new.
        var kept = shownItems.Zip(cards).Where(pair => MediaSource.IsOnline(pair.First.Path))
            .GroupBy(pair => pair.First.Path).ToDictionary(same => same.Key, same => same.First());
        shownItems = items;
        hasCards = true;
        cards.Clear();
        videoCards.Clear();
        foreach (var item in items)
        {
            var card = kept.Remove(item.Path, out var last) && IsSame(last.First, item) ? last.Second : CreateCard(item);
            cards.Add(card);
            if (item.IsVideo) videoCards.Add(card);
        }

        ApplySort();
        foreach (var card in cards) ApplyCardState(card);

        EmptyView.IsOpen = cards.Count == 0;
        ClearRecentButton.IsEnabled = cards.Count > 0;
    }

    private static bool IsSame(RecentlyPlayedItem one, RecentlyPlayedItem other) =>
        one with { Elsewhere = null } == other with { Elsewhere = null } && (one.Elsewhere ?? []).SequenceEqual(other.Elsewhere ?? []);

    // The store keeps recent items newest first, so Recent keeps that order. Title and Artist sort the cards.
    private void ApplySort()
    {
        IEnumerable<LibraryHubEntry> ordered = sortField switch
        {
            RecentSort.Title => cards.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase),
            RecentSort.Artist => cards.OrderBy(c => c.Artist, StringComparer.CurrentCultureIgnoreCase),
            _ => cards,
        };
        Show(ordered.ToArray());
        SortByText.Text = SortLabel(sortField);
    }

    // Changes only what differs, so the list keeps the controls of the other cards.
    private void Show(LibraryHubEntry[] wanted)
    {
        var staying = wanted.ToHashSet();
        for (var i = shownCards.Count - 1; i >= 0; i--)
            if (!staying.Contains(shownCards[i])) shownCards.RemoveAt(i);
        for (var i = 0; i < wanted.Length; i++)
        {
            if (i < shownCards.Count && ReferenceEquals(shownCards[i], wanted[i])) continue;
            var from = shownCards.IndexOf(wanted[i]);
            if (from < 0) shownCards.Insert(i, wanted[i]);
            else shownCards.Move(from, i);
        }
    }

    private LibraryHubEntry CreateCard(RecentlyPlayedItem item)
    {
        var elsewhere = item.Elsewhere ?? [];
        var entry = new LibraryHubEntry
        {
            Title = item.Title,
            Artist = item.Artist,
            Album = item.Album,
            Paths = new[] { item.Path },
            Elsewhere = elsewhere,
            ArtworkUrl = item.ArtworkUrl,
            Source = elsewhere.Aggregate(LibraryHubEntries.SourceOfPath(item.Path), (all, path) => all | LibraryHubEntries.SourceOfPath(path)),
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

    // Covers load as each card is realised. Video files use a frame, audio files their album art, and streamed items the picture their service gave.
    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;
        var container = args.ItemContainer;
        viewModel.Run(async () =>
        {
            if (await LibraryHubController.StaysAsync(sender, container, entry)) await LoadCoverAsync(entry);
        });
    }

    private async Task LoadCoverAsync(LibraryHubEntry entry)
    {
        var uri = MediaSource.IsOnline(entry.Paths[0]) ? Uri.TryCreate(entry.ArtworkUrl, UriKind.Absolute, out var picture) ? picture : null
            : videoCards.Contains(entry) ? await VideoThumbnailArtwork.LoadAsync(entry, settings.CacheVideoThumbnails)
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
            HubViews.Set("Home.Sort", field);
            SyncSortMenu();
            ApplySort();
        };
        return item;
    }

    private MenuFlyout BuildViewMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_AlbumArt"), showArt, value => HubViews.Set("Home.Art", showArt = value), ApplyAllCards, () => showTitle));
        flyout.Items.Add(LibraryHubController.CreateDetailToggle(Strings.Get("Hub_Toggle_Title"), showTitle, value => HubViews.Set("Home.Title", showTitle = value), ApplyAllCards, () => showArt));
        LibraryHubController.AddCardSizeOptions(flyout, () => cardSize, value => { HubViews.Set("Home.Size", cardSize = value); ApplyAllCards(); });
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
        HubViews.KeepLayout(CardStyleSwitch, "Home");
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
