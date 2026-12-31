using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

internal sealed partial class HubSearchPage : UserControl
{
    private readonly IContentHubHost host;
    private readonly SearchCards cards;
    private readonly SearchStartView start;
    private readonly LibrarySearchViewModel viewModel;
    // The groups on the page and what each shows, so one that has not changed stays as it is when others arrive.
    private readonly List<ShownSection> shownSections = new();
    private (string Query, string? Genre) shownSearch;
    private bool filterBarShown;
    private Storyboard? filterBarAnimation;

    private readonly SearchFilterToken[] filterTokens =
    {
        new(SearchCategory.All, "Search_Filter_All.Content"),
        new(SearchCategory.Songs, "Search_Filter_Songs.Content", "\uEC4F"),
        new(SearchCategory.Albums, "Search_Filter_Albums.Content", "\uED3B", UsesMediaPlayerIcons: true),
        new(SearchCategory.Artists, "Search_Filter_Artists.Content", "\uE716"),
        new(SearchCategory.Videos, "Search_Filter_Videos.Content", "\uE8B2"),
        new(SearchCategory.Playlists, "Search_Filter_Playlists.Content", "\uE93F", UsesMediaPlayerIcons: true),
    };

    // Raised when a result is clicked: an album or artist of the library or a service, or a service's playlist.
    public event EventHandler<LibraryHubEntry>? AlbumOpened;
    public event EventHandler<string>? ArtistOpened;
    public event EventHandler<StreamingHomeItem>? PlaylistOpened;

    // Raised by a result's Show album and Show artist menu items, with the song or album the menu was opened on.
    public event EventHandler<LibraryHubEntry>? ShowAlbumRequested;
    public event EventHandler<LibraryHubEntry>? ShowArtistRequested;

    public HubSearchPage(IContentHubHost host, IPlayerSettings settings)
    {
        InitializeComponent();
        this.host = host;
        cards = new SearchCards(host, settings);
        // A service's artist goes the way its menu's Show artist does, which opens it by its id there.
        var navigation = new SearchNavigation(
            OpenAlbum: album => AlbumOpened?.Invoke(this, album),
            OpenArtist: artist => ShowArtistRequested?.Invoke(this, artist),
            OpenPlaylist: playlist => PlaylistOpened?.Invoke(this, playlist));
        viewModel = new LibrarySearchViewModel(host, navigation);
        start = new SearchStartView(host, cards, navigation);
        start.SearchChosen += SearchFor;
        start.GenreChosen += viewModel.Browse;
        start.AlbumOpened += album => AlbumOpened?.Invoke(this, album);
        start.ArtistOpened += name => ArtistOpened?.Invoke(this, name);
        start.ShowAlbumRequested += item => ShowAlbumRequested?.Invoke(this, item);
        start.ShowArtistRequested += item => ShowArtistRequested?.Invoke(this, item);
        start.Refreshed += UpdateSearchState;
        StartHost.Child = start;
        TopCard.Opened += RememberSearch;
        viewModel.LibraryChanged += () => { if (IsLoaded && !viewModel.IsSearching) start.Refresh(); };
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LibrarySearchViewModel.Sections)) ApplyResults();
            if (e.PropertyName == nameof(LibrarySearchViewModel.IsSearchingOnline)) UpdateSearchState();
            if (e.PropertyName == nameof(LibrarySearchViewModel.AvailableFilters)) UpdateFilterAvailability();
            if (e.PropertyName is nameof(LibrarySearchViewModel.Query) or nameof(LibrarySearchViewModel.Genre)) UpdateSearchState();
        };
        Loaded += (_, _) =>
        {
            FocusSearch();
            start.Refresh();
        };
        SizeChanged += (_, e) =>
        {
            SortLabel.Visibility = (e.NewSize.Width >= WideSort).ToVisibility();
            HubMargins.Reach(this, ResultsHost, PageContent);
        };
        CharacterReceived += OnCharacterReceived;
        FilterTokens.ItemsSource = filterTokens;
        FilterTokens.SelectedItem = filterTokens[0];
        FilterTokens.SelectionChanged += OnFilterSelectionChanged;
        // The bar is hidden until the first search, and its tokens are only made once it shows.
        FilterTokens.SizeChanged += (_, _) => UpdateFilterAvailability();
        SortButton.Flyout = BuildSortMenu();
        UpdateSortLabel();
        UpdateSearchState();
        if (Motion.IsOn) return;
        CommunityToolkit.WinUI.Animations.Implicit.SetShowAnimations(StartHost, null);
        CommunityToolkit.WinUI.Animations.Implicit.SetShowAnimations(Results, null);
    }

    /// <summary>Fills in the search and runs it.</summary>
    internal void SearchFor(string text)
    {
        SearchBox.Text = text;
        viewModel.Query = text;
        viewModel.SearchNow();
    }

    /// <summary>Puts the cursor in the search box, once whatever opened the page is done with the focus.</summary>
    internal void FocusSearch() => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
    {
        if (IsLoaded) SearchBox.Focus(FocusState.Programmatic);
    });

    // Typing anywhere on the page goes on with the search. Space and Enter are for whatever has the focus.
    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs args)
    {
        if (args.Handled || char.IsControl(args.Character) || char.IsWhiteSpace(args.Character)) return;
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox) return;
        args.Handled = true;
        SearchBox.Text += args.Character;
        viewModel.Query = SearchBox.Text.Trim();
        SearchBox.Focus(FocusState.Programmatic);
        if (VisualTreeHelpers.FindDescendant<TextBox>(SearchBox) is { } box) box.SelectionStart = box.Text.Length;
    }

    // Results update as the user types. The view model debounces the query.
    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) viewModel.Query = sender.Text.Trim();
    }

    private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        viewModel.Query = args.QueryText.Trim();
        viewModel.SearchNow();
        RememberSearch();
    }

    // Results come as one types, so a search counts as made once it is entered or something it found is opened.
    private void RememberSearch() => RecentSearches.Add(viewModel.Query);

    // Escape goes back to the start, and down to what is below the box.
    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && viewModel.IsSearching)
        {
            LeaveSearch();
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Down && FocusManager.FindFirstFocusableElement(ResultsHost) is Control first)
        {
            first.Focus(FocusState.Keyboard);
            e.Handled = true;
        }
    }

    private void OnLeaveGenreClick(object sender, RoutedEventArgs e) => LeaveSearch();

    private void LeaveSearch()
    {
        SearchBox.Text = string.Empty;
        viewModel.Browse(null);
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void OnShuffleGenreClick(object sender, RoutedEventArgs e)
    {
        if (viewModel.Genre is not { } genre) return;
        var songs = LibrarySearch.OfGenre(host.HubCatalog, genre, SearchCategory.Songs, LibrarySortField.Title, descending: false);
        var paths = songs.SelectMany(section => section.Entries).SelectMany(song => song.Paths).ToArray();
        if (paths.Length > 0) host.Run(() => host.OpenShuffledAsync(paths));
    }

    private void OnFilterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilterTokens.SelectedItem is not SearchFilterToken token) return;
        viewModel.Filter = token.Category;
        UpdateSearchState();
        ResultsHost.ChangeView(null, 0, null, disableAnimation: true);
        FocusSearch();
    }

    private void SelectFilter(SearchCategory filter)
    {
        var token = filterTokens.FirstOrDefault(t => t.Category == filter);
        if (token is not null) FilterTokens.SelectedItem = token;
    }

    // Disables a filter token when its section has no matches. Token containers are created lazily, so this also runs once they are there.
    private void UpdateFilterAvailability()
    {
        var available = viewModel.AvailableFilters;
        foreach (var token in filterTokens)
        {
            if (FilterTokens.ContainerFromItem(token) is Control container)
            {
                // All of nothing is still a choice.
                container.IsEnabled = token.Category == SearchCategory.All || available.Contains(token.Category);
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

    private void UpdateSortLabel() => SortByText.Text = sortFieldItems.FirstOrDefault(item => item.Field == viewModel.SortField).Item?.Text ?? string.Empty;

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
        storyboard.Play();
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

    // The start page shows until something is typed. The filter bar and results only show once there is a query.
    private void UpdateSearchState()
    {
        var isSearching = viewModel.IsSearching;
        var wasSearching = Results.Visibility == Visibility.Visible;

        SetFilterBarShown(isSearching);
        StartHost.Visibility = (!isSearching).ToVisibility();
        StartView.IsOpen = !isSearching && start.IsEmpty;
        Results.Visibility = isSearching.ToVisibility();
        OnlineProgress.Visibility = (isSearching && viewModel.IsSearchingOnline).ToVisibility();
        // In a genre there is no best match, so those can always be sorted.
        SortButton.Visibility = (viewModel.Filter != SearchCategory.All || viewModel.Genre is not null).ToVisibility();
        GenreHeader.Visibility = (viewModel.Genre is not null).ToVisibility();
        if (viewModel.Genre is { } genre) GenreTitle.Text = genre;
        if (!isSearching) NoResultsView.IsOpen = false;
        if (isSearching == wasSearching) return;

        ResultsHost.ChangeView(null, 0, null, disableAnimation: true);
        if (!isSearching)
        {
            FilterTokens.SelectedItem = filterTokens[0];
            start.Refresh();
        }
    }

    private void ApplyResults()
    {
        var sections = viewModel.Sections;
        var next = new List<ShownSection>(sections.Count);
        foreach (var section in sections)
        {
            // The one thing in it is already the best match above.
            if (viewModel.Top is { } top && !section.HasMore && section.Entries.Count == 1 && ReferenceEquals(section.Entries[0], top.Entry)) continue;
            // A filter's one group needs no heading: the filter bar already names it.
            var isOverview = viewModel.Filter == SearchCategory.All;
            var hasHeading = isOverview || sections.Count > 1 || section.Provider is not null;
            var shown = shownSections.FirstOrDefault(earlier => earlier.HasHeading == hasHeading && earlier.IsOverview == isOverview && IsStartOf(earlier, section));
            if (shown is null) next.Add(isOverview && section.Category != SearchCategory.Songs ? BuildStrip(section) : BuildSection(section, hasHeading, isOverview));
            else
            {
                foreach (var entry in section.Entries.Skip(shown.Entries.Count).ToArray()) shown.Entries.Add(entry);
                next.Add(shown);
            }
        }
        shownSections.Clear();
        shownSections.AddRange(next);
        ShowTop(next);
        ShowSectionViews(next.Select(section => section.View).Where(view => !ReferenceEquals(view, TopSongs.Child)).ToList());

        UpdateSearchState();
        // Another search starts at its top, while more of the same leaves the page where it is.
        var search = (viewModel.Query, viewModel.Genre);
        if (search != shownSearch) ResultsHost.ChangeView(null, 0, null, disableAnimation: true);
        shownSearch = search;
        // Only a finished search can report no results, so this is not set while the debounce is pending or the
        // service has yet to answer.
        NoResultsView.IsOpen = viewModel.IsSearching && !viewModel.HasResults && !viewModel.IsSearchingOnline;
    }

    // One group on the page, and the entries it lists, which more can be added to.
    private sealed record ShownSection(SearchSection Section, bool HasHeading, bool IsOverview, ObservableCollection<LibraryHubEntry> Entries, UIElement View);

    // The best match, with the songs beside it.
    private void ShowTop(List<ShownSection> sections)
    {
        var songs = viewModel.Top is null ? null : sections.FirstOrDefault(section => section.Section.Category == SearchCategory.Songs)?.View;
        TopRow.Visibility = (viewModel.Top is not null).ToVisibility();
        if (!ReferenceEquals(TopSongs.Child, songs))
        {
            // It can be in one place only.
            TopSongs.Child = null;
            if (songs is not null) ResultsSections.Children.Remove(songs);
            TopSongs.Child = songs;
        }
        PlaceTop(Results.ActualWidth);
        if (viewModel.Top is not { } top || ReferenceEquals(TopCard.Entry, top.Entry)) return;

        var category = top.Section.Category;
        LibraryHubController.AttachCommands(top.Entry, cards.Play, item => Open(item, category));
        TopCard.Show(top.Entry, category, top.Section.Provider);
        if (top.Entry.Card.Cover is not null) return;
        if (top.Section.Provider is null) cards.LoadCover(top.Entry, category);
        else StreamingCardFactory.LoadArtwork(top.Entry);
    }

    private void OnResultsSizeChanged(object sender, SizeChangedEventArgs e) => PlaceTop(e.NewSize.Width);

    private void PlaceTop(double width)
    {
        var isWide = width >= WideTop && TopSongs.Child is not null;
        SongsColumn.Width = isWide ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        TopRow.ColumnSpacing = isWide ? 24 : 0;
        TopRow.RowSpacing = isWide || TopSongs.Child is null ? 0 : 20;
        Grid.SetColumn(TopSongs, isWide ? 1 : 0);
        Grid.SetRow(TopSongs, isWide ? 0 : 1);
        // By itself on a wide page it would be mostly empty.
        TopCard.MaxWidth = isWide || TopSongs.Child is not null ? double.PositiveInfinity : WidestTopCard;
        TopCard.HorizontalAlignment = HorizontalAlignment.Stretch;
    }

    private void OnTopRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (viewModel.Top is not { } top) return;
        TopCard.DataContext = top.Entry;
        OnSectionItemRightTapped(e, TopCard, top.Section);
    }

    // Further results go on the end of the group already there, so what is being looked at stays where it is.
    private static bool IsStartOf(ShownSection shown, SearchSection section) =>
        shown.Section.Category == section.Category && shown.Section.Provider == section.Provider && shown.Section.HasMore == section.HasMore &&
        shown.Entries.Count <= section.Entries.Count && shown.Entries.SequenceEqual(section.Entries.Take(shown.Entries.Count));

    // Moves only what has to move: a view taken out and put back would play its entrance again.
    private void ShowSectionViews(IReadOnlyList<UIElement> views)
    {
        var children = ResultsSections.Children;
        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (!views.Contains(children[i])) children.RemoveAt(i);
        }
        for (var i = 0; i < views.Count; i++)
        {
            if (i < children.Count && ReferenceEquals(children[i], views[i])) continue;
            children.Remove(views[i]);
            children.Insert(i, views[i]);
        }
    }

    // Each section uses its own default presentation: Songs as a list, everything else as cards.
    // With every kind on the page, each but the songs is one row that goes sideways.
    private ShownSection BuildStrip(SearchSection section)
    {
        var entries = new ObservableCollection<LibraryHubEntry>(section.Entries);
        var strip = new MediaStripSection { Title = HeadingOf(section), ItemTemplate = SearchCards.TemplateFor(section.Category), ItemsSource = entries };
        if (section.Provider is null) strip.Prepare = entry => PrepareLibraryCard(entry, section.Category);
        if (section.HasMore) strip.ActionText = Strings.Get("Search_ShowAll");
        strip.ActionRequested += () => SelectFilter(section.Category);
        strip.CardOpened += RememberSearch;
        strip.RightTapped += (_, args) => OnSectionItemRightTapped(args, strip, section);
        return new ShownSection(section, HasHeading: true, IsOverview: true, entries, strip);
    }

    private void PrepareLibraryCard(LibraryHubEntry entry, SearchCategory kind)
    {
        LibraryHubController.AttachCommands(entry, cards.Play, item => Open(item, kind));
        cards.Prepare(entry, kind);
    }

    private ShownSection BuildSection(SearchSection section, bool hasHeading, bool isOverview)
    {
        var panel = new StackPanel { Spacing = 12 };
        if (hasHeading) panel.Children.Add(BuildHeading(section));

        var isSongs = section.Category == SearchCategory.Songs;
        ListViewBase list = isSongs
            ? new ListView
            {
                ItemTemplate = (DataTemplate)Resources["SearchSongRowTemplate"],
                Style = (Style)Application.Current.Resources["MediaListViewStyle"],
            }
            : new GridView
            {
                ItemTemplate = SearchCards.TemplateFor(section.Category),
                ItemContainerStyle = (Style)Application.Current.Resources["GridViewItemMediaCardStyle"],
            };
        RestingList.SetIsEnabled(list, true);
        // The pictures line up with the headings, and the room around each reaches past them.
        list.Margin = isSongs ? new Thickness(-SongRoom, 0, -SongRoom, 0) : new Thickness(-CardInset, 0, -CardInset, 0);
        list.SelectionMode = ListViewSelectionMode.None;
        list.IsItemClickEnabled = true;
        ScrollViewer.SetIsVerticalScrollChainingEnabled(list, false);
        list.ItemClick += OnItemClick;
        list.RightTapped += (_, args) => OnSectionItemRightTapped(args, list, section);
        // The library's items get their commands as they are realised; a service's come with theirs.
        list.ContainerContentChanging += (_, args) =>
        {
            if (isSongs)
            {
                if (args.Item is LibraryHubEntry song) LibraryHubController.AttachCommands(song, cards.Play, item => Open(item, section.Category));
            }
            else if (section.Provider is null)
            {
                if (LibraryHubController.PrepareCard(args) && args.Item is LibraryHubEntry entry) PrepareLibraryCard(entry, section.Category);
            }
            else StreamingCardFactory.PrepareCard(args);
        };
        var entries = new ObservableCollection<LibraryHubEntry>(section.Entries);
        list.ItemsSource = entries;
        panel.Children.Add(list);
        return new ShownSection(section, hasHeading, isOverview, entries, panel);
    }

    private static string HeadingOf(SearchSection section)
    {
        var name = Strings.Get(SectionKey(section.Category));
        return section.Provider is { } provider ? Strings.Format("Search_Section_OnService", name, StreamingProviderNames.Of(provider)) : name;
    }

    private UIElement BuildHeading(SearchSection section)
    {
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        heading.Children.Add(new TextBlock
        {
            Text = HeadingOf(section),
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        AutomationProperties.SetHeadingLevel(heading.Children[0], Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        if (section.HasMore)
        {
            var showAll = new HyperlinkButton { Content = Strings.Get("Search_ShowAll"), Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(showAll, $"{showAll.Content}, {HeadingOf(section)}");
            showAll.Click += (_, _) => SelectFilter(section.Category);
            heading.Children.Add(showAll);
        }
        return heading;
    }

    // A click opens what has a page of its own and plays the rest.
    private void Open(LibraryHubEntry entry, SearchCategory kind)
    {
        if (kind == SearchCategory.Albums) AlbumOpened?.Invoke(this, entry);
        else if (kind == SearchCategory.Artists) ArtistOpened?.Invoke(this, entry.Title);
        else cards.Play(entry);
    }

    private const double FilterBarSlideDistance = 16;
    // From the side of a row or card to the picture in it.
    private const double SongRoom = 18;
    private const double CardInset = 4;
    // From here on the button says what the results are sorted by, and the songs fit beside the best match.
    private const double WideSort = 760;
    private const double WideTop = 780;
    private const double WidestTopCard = 480;

    private static string SectionKey(SearchCategory kind) => kind switch
    {
        SearchCategory.Songs => "Search_Section_Songs",
        SearchCategory.Albums => "Search_Section_Albums",
        SearchCategory.Artists => "Search_Section_Artists",
        SearchCategory.Playlists => "Search_Section_Playlists",
        _ => "Search_Section_Videos",
    };

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not LibraryHubEntry entry) return;
        RememberSearch();
        entry.OpenCommand?.Execute(null);
    }

    // An artist's menu keeps its Artist info item as it was: there the artist callback means that item, not a song's artist.
    private void OnSectionItemRightTapped(RightTappedRoutedEventArgs e, UIElement anchor, SearchSection section)
    {
        void ShowAlbum(LibraryHubEntry item) => ShowAlbumRequested?.Invoke(this, item);
        void ShowArtist(LibraryHubEntry item) => ShowArtistRequested?.Invoke(this, item);

        if (section.Provider is not null)
        {
            LibraryContextMenu.ShowStreamingItem(e, anchor, host, ShowAlbum, ShowArtist);
            return;
        }
        var kind = SearchCards.HubKindFor(section.Category);
        LibraryContextMenu.Show(e, anchor, kind, host, ShowAlbum, kind == LibraryHubKind.Artists ? null : ShowArtist);
    }
}
