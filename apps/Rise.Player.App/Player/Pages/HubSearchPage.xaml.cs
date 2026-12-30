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
    private readonly IPlayerSettings settings;
    private readonly LibrarySearchViewModel viewModel;
    // The groups on the page and what each shows, so one that has not changed stays as it is when others arrive.
    private readonly List<ShownSection> shownSections = new();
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
        this.settings = settings;
        // A service's artist goes the way its menu's Show artist does, which opens it by its id there.
        viewModel = new LibrarySearchViewModel(host, new SearchNavigation(
            OpenAlbum: album => AlbumOpened?.Invoke(this, album),
            OpenArtist: artist => ShowArtistRequested?.Invoke(this, artist),
            OpenPlaylist: playlist => PlaylistOpened?.Invoke(this, playlist)));
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LibrarySearchViewModel.Sections)) ApplyResults();
            if (e.PropertyName == nameof(LibrarySearchViewModel.IsSearchingOnline)) UpdateSearchState();
            if (e.PropertyName == nameof(LibrarySearchViewModel.AvailableFilters)) UpdateFilterAvailability();
            if (e.PropertyName == nameof(LibrarySearchViewModel.Query)) UpdateSearchState();
        };
        Loaded += (_, _) => FocusSearch();
        CharacterReceived += OnCharacterReceived;
        FilterTokens.ItemsSource = filterTokens;
        FilterTokens.SelectedItem = filterTokens[0];
        FilterTokens.SelectionChanged += OnFilterSelectionChanged;
        FilterTokens.Loaded += (_, _) => UpdateFilterAvailability();
        SortButton.Flyout = BuildSortMenu();
        UpdateSortLabel();
        UpdateSearchState();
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
    }

    private void OnFilterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilterTokens.SelectedItem is not SearchFilterToken token) return;
        viewModel.Filter = token.Category;
        ResultsHost.ChangeView(null, 0, null, disableAnimation: true);
        FocusSearch();
    }

    private void SelectFilter(SearchCategory filter)
    {
        var token = filterTokens.FirstOrDefault(t => t.Category == filter);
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
                container.IsEnabled = available.Contains(token.Category);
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

    // The start prompt shows until something is typed. The filter bar and results only show once there is a query.
    private void UpdateSearchState()
    {
        var hasQuery = !string.IsNullOrWhiteSpace(viewModel.Query);

        SetFilterBarShown(hasQuery);
        StartView.IsOpen = !hasQuery;
        OnlineProgress.Visibility = hasQuery && viewModel.IsSearchingOnline ? Visibility.Visible : Visibility.Collapsed;
        if (!hasQuery) NoResultsView.IsOpen = false;
        ResultsHost.Visibility = hasQuery && viewModel.HasResults ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyResults()
    {
        var sections = viewModel.Sections;
        var next = new List<ShownSection>(sections.Count);
        foreach (var section in sections)
        {
            // A filter's one group needs no heading: the filter bar already names it.
            var hasHeading = viewModel.Filter == SearchCategory.All || sections.Count > 1 || section.Provider is not null;
            var shown = shownSections.FirstOrDefault(earlier => earlier.HasHeading == hasHeading && IsStartOf(earlier, section));
            if (shown is null) next.Add(BuildSection(section, hasHeading));
            else
            {
                foreach (var entry in section.Entries.Skip(shown.Entries.Count).ToArray()) shown.Entries.Add(entry);
                next.Add(shown);
            }
        }
        shownSections.Clear();
        shownSections.AddRange(next);
        ShowSectionViews(next.Select(section => section.View).ToList());

        UpdateSearchState();
        // Only a finished search can report no results, so this is not set while the debounce is pending or the
        // service has yet to answer.
        NoResultsView.IsOpen = !string.IsNullOrWhiteSpace(viewModel.Query) && !viewModel.HasResults && !viewModel.IsSearchingOnline;
    }

    // One group on the page, and the entries it lists, which more can be added to.
    private sealed record ShownSection(SearchSection Section, bool HasHeading, ObservableCollection<LibraryHubEntry> Entries, UIElement View);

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
    private ShownSection BuildSection(SearchSection section, bool hasHeading)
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
                ItemTemplate = CardTemplateFor(section.Category),
                ItemContainerStyle = (Style)Application.Current.Resources["GridViewItemMediaCardStyle"],
            };
        RestingList.SetIsEnabled(list, true);
        list.SelectionMode = ListViewSelectionMode.None;
        list.IsItemClickEnabled = true;
        ScrollViewer.SetIsVerticalScrollChainingEnabled(list, false);
        list.ItemClick += OnItemClick;
        list.RightTapped += (_, args) => OnSectionItemRightTapped(args, list, section);
        // The library's items get their commands as they are realised; a service's come with theirs.
        list.ContainerContentChanging += (_, args) =>
        {
            if (args.Item is LibraryHubEntry entry) LibraryHubController.AttachCommands(entry, Play, item => Open(item, section.Category));
            if (isSongs) return;
            if (section.Provider is null) OnLibraryCardContentChanging(args, section.Category);
            else StreamingCardFactory.PrepareCard(args);
        };
        var entries = new ObservableCollection<LibraryHubEntry>(section.Entries);
        list.ItemsSource = entries;
        panel.Children.Add(list);
        return new ShownSection(section, hasHeading, entries, panel);
    }

    private UIElement BuildHeading(SearchSection section)
    {
        var name = Strings.Get(SectionKey(section.Category));
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        heading.Children.Add(new TextBlock
        {
            Text = section.Provider is { } provider
                ? Strings.Format("Search_Section_OnService", name, StreamingProviderNames.Of(provider))
                : name,
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (section.HasMore)
        {
            var showAll = new HyperlinkButton { Content = Strings.Get("Search_ShowAll"), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(showAll, $"{showAll.Content}, {name}");
            showAll.Click += (_, _) => SelectFilter(section.Category);
            heading.Children.Add(showAll);
        }
        return heading;
    }

    private DataTemplate CardTemplateFor(SearchCategory kind) => (DataTemplate)Application.Current.Resources[kind switch
    {
        SearchCategory.Videos => "SharedWideVideoCardTemplate",
        SearchCategory.Artists => "SharedArtistCardTemplate",
        _ => "SharedAlbumCardTemplate",
    }];

    // Card covers load as each card is realised, so only visible cards decode art.
    private void OnLibraryCardContentChanging(ContainerContentChangingEventArgs args, SearchCategory kind)
    {
        if (!LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;

        if (kind == SearchCategory.Videos)
        {
            entry.Card.SetSize(LibraryCardSize.Small);
            entry.Card.RuntimeVisibility = Visibility.Visible;
        }
        else if (kind == SearchCategory.Artists)
        {
            entry.Card.TrackCountVisibility = Visibility.Visible;
        }
        host.Run(() => LoadCoverAsync(entry, kind));
    }

    private async Task LoadCoverAsync(LibraryHubEntry entry, SearchCategory kind)
    {
        if (await LoadCoverUriAsync(entry, kind) is { } uri) LibraryHubController.ApplyCover(entry.Card, uri);
    }

    private Task<Uri?> LoadCoverUriAsync(LibraryHubEntry entry, SearchCategory kind) => kind switch
    {
        SearchCategory.Videos => VideoThumbnailArtwork.LoadAsync(entry, settings.CacheVideoThumbnails),
        SearchCategory.Artists => ArtistCardArtwork.LoadAsync(entry.Title, ApplePicture.Photo, settings),
        _ => AlbumCardArtwork.LoadAsync(entry, settings.CacheAlbumArt),
    };

    private void Play(LibraryHubEntry entry) => host.Run(() => host.OpenAsync(entry.Paths, scanFolder: false));

    // A click opens what has a page of its own and plays the rest.
    private void Open(LibraryHubEntry entry, SearchCategory kind)
    {
        if (kind == SearchCategory.Albums) AlbumOpened?.Invoke(this, entry);
        else if (kind == SearchCategory.Artists) ArtistOpened?.Invoke(this, entry.Title);
        else Play(entry);
    }

    private const double FilterBarSlideDistance = 16;

    private static string SectionKey(SearchCategory kind) => kind switch
    {
        SearchCategory.Songs => "Search_Section_Songs",
        SearchCategory.Albums => "Search_Section_Albums",
        SearchCategory.Artists => "Search_Section_Artists",
        SearchCategory.Playlists => "Search_Section_Playlists",
        _ => "Search_Section_Videos",
    };

    private static LibraryHubKind HubKindFor(SearchCategory kind) => kind switch
    {
        SearchCategory.Albums => LibraryHubKind.Albums,
        SearchCategory.Artists => LibraryHubKind.Artists,
        SearchCategory.Videos => LibraryHubKind.Videos,
        _ => LibraryHubKind.Songs,
    };

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry entry) entry.OpenCommand?.Execute(null);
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
        var kind = HubKindFor(section.Category);
        LibraryContextMenu.Show(e, anchor, kind, host, ShowAlbum, kind == LibraryHubKind.Artists ? null : ShowArtist);
    }
}
