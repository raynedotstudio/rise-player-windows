using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library;

namespace Rise.App.Player;

internal sealed partial class HubSearchPage : UserControl
{
    private readonly IContentHubHost host;
    private readonly IPlayerSettings settings;
    private readonly LibrarySearchViewModel viewModel;
    private CancellationTokenSource? coverCts;
    private bool filterBarShown;
    private Storyboard? filterBarAnimation;

    private readonly SearchFilterToken[] filterTokens =
    {
        new(LibrarySearchFilter.All, "Search_Filter_All.Content"),
        new(LibrarySearchFilter.Songs, "Search_Filter_Songs.Content", "\uEC4F"),
        new(LibrarySearchFilter.Albums, "Search_Filter_Albums.Content", "\uED3B", UsesMediaPlayerIcons: true),
        new(LibrarySearchFilter.Artists, "Search_Filter_Artists.Content", "\uE716"),
        new(LibrarySearchFilter.Videos, "Search_Filter_Videos.Content", "\uE8B2"),
    };

    // Raised by a result's Show album and Show artist menu items, with the song or album the menu was opened on.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    public HubSearchPage(IContentHubHost host, IPlayerSettings settings)
    {
        InitializeComponent();
        this.host = host;
        this.settings = settings;
        viewModel = new LibrarySearchViewModel(host);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LibrarySearchViewModel.Sections) or nameof(LibrarySearchViewModel.HasResults)) ApplyResults();
            if (e.PropertyName == nameof(LibrarySearchViewModel.AvailableFilters)) UpdateFilterAvailability();
            if (e.PropertyName == nameof(LibrarySearchViewModel.Query)) UpdateSearchState();
        };
        Loaded += (_, _) => SearchBox.Focus(FocusState.Programmatic);
        FilterTokens.ItemsSource = filterTokens;
        FilterTokens.SelectedItem = filterTokens[0];
        FilterTokens.SelectionChanged += OnFilterSelectionChanged;
        FilterTokens.Loaded += (_, _) => UpdateFilterAvailability();
        SortButton.Flyout = BuildSortMenu();
        UpdateSortLabel();
        UpdateSearchState();
        Unloaded += (_, _) => CancelCovers();
    }

    // Results update as the user types. The view model debounces the query.
    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        viewModel.Query = sender.Text.Trim();
    }

    private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        viewModel.Query = args.QueryText.Trim();
        viewModel.SearchNow();
    }

    private void OnFilterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilterTokens.SelectedItem is not SearchFilterToken token) return;
        viewModel.Filter = token.Filter;
    }

    private void SelectFilter(LibrarySearchFilter filter)
    {
        var token = filterTokens.FirstOrDefault(t => t.Filter == filter);
        if (token is not null) FilterTokens.SelectedItem = token;
    }

    // Disables a filter token when its section has no matches. Token containers are created lazily, so this also runs on Loaded.
    private void UpdateFilterAvailability()
    {
        var available = viewModel.AvailableFilters;
        foreach (var token in filterTokens)
        {
            if (FilterTokens.ContainerFromItem(token) is Control container)
            {
                container.IsEnabled = available is null || available.Contains(token.Filter);
            }
        }
    }

    private readonly List<(LibrarySortField Field, RadioMenuFlyoutItem Item)> sortFieldItems = new();
    private RadioMenuFlyoutItem? ascendingSortItem;
    private RadioMenuFlyoutItem? descendingSortItem;

    private MenuFlyout BuildSortMenu()
    {
        var flyout = new MenuFlyout();
        var fields = new (string Label, LibrarySortField Field)[]
        {
            (Strings.Get("Hub_Sort_Title"), LibrarySortField.Title),
            (Strings.Get("Hub_Sort_Album"), LibrarySortField.Album),
            (Strings.Get("Hub_Sort_MainArtist"), LibrarySortField.Artist),
            (Strings.Get("Hub_Sort_Genre"), LibrarySortField.Genre),
            (Strings.Get("Hub_Sort_ReleaseYear"), LibrarySortField.Year),
            (Strings.Get("Hub_Sort_DateAdded"), LibrarySortField.Created),
        };
        sortFieldItems.Clear();
        foreach (var (label, field) in fields)
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = "SearchSortField", IsChecked = field == viewModel.SortField };
            item.Click += (_, _) => SetSort(field, viewModel.Descending);
            flyout.Items.Add(item);
            sortFieldItems.Add((field, item));
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        ascendingSortItem = new RadioMenuFlyoutItem { Text = Strings.Get("Hub_Sort_Ascending"), GroupName = "SearchSortDirection", IsChecked = !viewModel.Descending };
        ascendingSortItem.Click += (_, _) => SetSort(viewModel.SortField, false);
        flyout.Items.Add(ascendingSortItem);
        descendingSortItem = new RadioMenuFlyoutItem { Text = Strings.Get("Hub_Sort_Descending"), GroupName = "SearchSortDirection", IsChecked = viewModel.Descending };
        descendingSortItem.Click += (_, _) => SetSort(viewModel.SortField, true);
        flyout.Items.Add(descendingSortItem);
        flyout.Opening += (_, _) => SyncSortMenu();
        return flyout;
    }

    private void SyncSortMenu()
    {
        foreach (var (field, item) in sortFieldItems) item.IsChecked = field == viewModel.SortField;
        if (ascendingSortItem is not null) ascendingSortItem.IsChecked = !viewModel.Descending;
        if (descendingSortItem is not null) descendingSortItem.IsChecked = viewModel.Descending;
    }

    private void SetSort(LibrarySortField field, bool descending)
    {
        viewModel.SortField = field;
        viewModel.Descending = descending;
        SyncSortMenu();
        UpdateSortLabel();
    }

    private void UpdateSortLabel() => SortByText.Text = viewModel.SortField.ToString();

    // Slides the filter bar down when a query starts and back up when it is cleared. Collapses it once the slide-up finishes.
    private void SetFilterBarShown(bool shown)
    {
        if (shown == filterBarShown) return;
        filterBarShown = shown;

        filterBarAnimation?.Stop();
        var transform = (TranslateTransform)FilterBar.RenderTransform;
        if (shown) FilterBar.Visibility = Visibility.Visible;

        var storyboard = new Storyboard();
        storyboard.Children.Add(AnimateFilterBar(FilterBar, nameof(UIElement.Opacity), FilterBar.Opacity, shown ? 1 : 0));
        storyboard.Children.Add(AnimateFilterBar(transform, nameof(TranslateTransform.Y), transform.Y, shown ? 0 : -FilterBarSlideDistance));
        if (!shown) storyboard.Completed += (_, _) => FilterBar.Visibility = Visibility.Collapsed;
        filterBarAnimation = storyboard;
        storyboard.Begin();
    }

    private static DoubleAnimation AnimateFilterBar(DependencyObject target, string property, double from, double to)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    // The start prompt shows until something is typed. The filter bar and results only show once there is a query.
    private void UpdateSearchState()
    {
        var hasQuery = !string.IsNullOrWhiteSpace(viewModel.Query);
        var showResults = hasQuery && viewModel.HasResults;

        SetFilterBarShown(hasQuery);
        StartView.IsOpen = !hasQuery;
        if (!hasQuery) NoResultsView.IsOpen = false;
        ResultsHost.Visibility = showResults ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyResults()
    {
        ResultsSections.Children.Clear();
        CancelCovers();
        foreach (var section in viewModel.Sections) ResultsSections.Children.Add(BuildSection(section));
        UpdateSearchState();
        // Only a completed search can report no results, so this is not set while the debounce is pending.
        NoResultsView.IsOpen = !string.IsNullOrWhiteSpace(viewModel.Query) && !viewModel.HasResults;
    }

    // Each section uses its own default presentation: Songs as a list, Albums/Artists/Videos as cards.
    private UIElement BuildSection(LibrarySearchSection section)
    {
        var panel = new StackPanel { Spacing = 12 };
        if (viewModel.Filter == LibrarySearchFilter.All)
        {
            panel.Children.Add(new TextBlock
            {
                Text = Strings.Get(SectionKey(section.Kind)),
                Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        var hubKind = HubKindFor(section.Kind);
        if (section.Kind == LibrarySearchFilter.Songs)
        {
            var list = new ListView
            {
                SelectionMode = ListViewSelectionMode.None,
                IsItemClickEnabled = true,
                ItemTemplate = (DataTemplate)Resources["SearchSongRowTemplate"],
                Style = (Style)Application.Current.Resources["MediaListViewStyle"],
                ItemsSource = section.Entries,
            };
            ScrollViewer.SetIsVerticalScrollChainingEnabled(list, false);
            list.ItemClick += OnItemClick;
            list.RightTapped += (_, args) => OnSectionItemRightTapped(args, list, hubKind);
            // A row's play button runs its entry's command, attached as the row is realised, like a card's.
            list.ContainerContentChanging += (_, args) =>
            {
                if (args.Item is LibraryHubEntry entry) LibraryHubController.AttachCommands(entry, Play, _ => { });
            };
            panel.Children.Add(list);
            return panel;
        }

        var grid = new GridView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            ItemTemplate = CardTemplateFor(section.Kind),
            ItemContainerStyle = (Style)Application.Current.Resources["GridViewItemMediaCardStyle"],
            ItemsSource = section.Entries,
        };
        ScrollViewer.SetIsVerticalScrollChainingEnabled(grid, false);
        grid.ItemClick += OnItemClick;
        grid.RightTapped += (_, args) => OnSectionItemRightTapped(args, grid, hubKind);
        grid.ContainerContentChanging += (_, args) => OnGridContainerContentChanging(args, section.Kind);
        panel.Children.Add(grid);
        return panel;
    }

    private DataTemplate CardTemplateFor(LibrarySearchFilter kind) => (DataTemplate)Application.Current.Resources[kind switch
    {
        LibrarySearchFilter.Videos => "SharedWideVideoCardTemplate",
        LibrarySearchFilter.Artists => "SharedArtistCardTemplate",
        _ => "SharedAlbumCardTemplate",
    }];

    // Card covers load as each card is realised, so only visible cards decode art.
    private void OnGridContainerContentChanging(ContainerContentChangingEventArgs args, LibrarySearchFilter kind)
    {
        if (!LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;

        LibraryHubController.AttachCommands(entry, Play, _ => { });
        if (kind == LibrarySearchFilter.Videos)
        {
            entry.Card.SetSize(LibraryCardSize.Small);
            entry.Card.RuntimeVisibility = Visibility.Visible;
        }
        else if (kind == LibrarySearchFilter.Artists)
        {
            entry.Card.TrackCountVisibility = Visibility.Visible;
        }
        coverCts ??= new CancellationTokenSource();
        host.Run(() => LoadCoverAsync(entry, kind, coverCts.Token));
    }

    private async Task LoadCoverAsync(LibraryHubEntry entry, LibrarySearchFilter kind, CancellationToken ct)
    {
        var uri = await LoadCoverUriAsync(entry, kind).WaitAsync(ct);
        if (uri is null || ct.IsCancellationRequested) return;
        LibraryHubController.ApplyCover(entry.Card, uri);
    }

    private Task<Uri?> LoadCoverUriAsync(LibraryHubEntry entry, LibrarySearchFilter kind) => kind switch
    {
        LibrarySearchFilter.Videos => VideoThumbnailArtwork.LoadAsync(entry, settings.CacheVideoThumbnails),
        LibrarySearchFilter.Artists => ArtistCardArtwork.LoadAsync(entry.Title, ArtistArtKind.Photo, settings),
        _ => AlbumCardArtwork.LoadAsync(entry, settings.CacheAlbumArt),
    };

    private void Play(LibraryHubEntry entry) => host.Run(() => host.OpenAsync(entry.Paths, scanFolder: false));

    private void CancelCovers()
    {
        coverCts?.Cancel();
        coverCts?.Dispose();
        coverCts = null;
    }

    private const double FilterBarSlideDistance = 16;

    private static string SectionKey(LibrarySearchFilter kind) => kind switch
    {
        LibrarySearchFilter.Songs => "Search_Section_Songs",
        LibrarySearchFilter.Albums => "Search_Section_Albums",
        LibrarySearchFilter.Artists => "Search_Section_Artists",
        _ => "Search_Section_Videos",
    };

    private static LibraryHubKind HubKindFor(LibrarySearchFilter kind) => kind switch
    {
        LibrarySearchFilter.Albums => LibraryHubKind.Albums,
        LibrarySearchFilter.Artists => LibraryHubKind.Artists,
        LibrarySearchFilter.Videos => LibraryHubKind.Videos,
        _ => LibraryHubKind.Songs,
    };

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry entry) Play(entry);
    }

    // An artist's menu keeps its Artist info item as it was: there the artist callback means that item, not a song's artist.
    private void OnSectionItemRightTapped(RightTappedRoutedEventArgs e, UIElement anchor, LibraryHubKind kind)
    {
        LibraryContextMenu.Show(e, anchor, kind, host,
            showAlbum: item => ShowAlbumRequested?.Invoke(this, item),
            showArtist: kind == LibraryHubKind.Artists ? null : item => ShowArtistRequested?.Invoke(this, item));
    }
}
