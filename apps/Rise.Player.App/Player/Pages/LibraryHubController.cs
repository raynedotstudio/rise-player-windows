using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library;
using Windows.Foundation;

namespace Rise.App.Player;

// Shared state for a music or video Hub page: sorting, semantic-zoom groups, playback and library refresh.
public sealed class LibraryHubController
{
    private readonly IContentHubHost viewModel;
    private readonly LibraryHubKind kind;
    private readonly SemanticZoom zoom;
    private readonly ListViewBase zoomedIn;
    private readonly ListViewBase zoomedOut;
    private readonly FrameworkElement commandBar;
    private readonly ProgressRing indexingRing;
    private readonly Run? sortByText;
    private readonly FrameworkElement? header;
    private readonly ContentUnavailableView? emptyView;

    private LibrarySortField sortField;
    private bool isIndexing;
    private volatile bool isOutOfDate;
    private bool descending;
    private bool grouped;
    private bool isEmpty = true;
    private Dictionary<LibrarySortField, string> sortLabels = new();
    private readonly Dictionary<LibrarySortField, RadioMenuFlyoutItem> sortItems = new();
    private RadioMenuFlyoutItem? ascendingItem;
    private RadioMenuFlyoutItem? descendingItem;
    private ToggleMenuFlyoutItem? groupItem;
    private DropDownButton? sourceButton;
    private Run? sourceText;
    private readonly Dictionary<LibrarySourceFilter, RadioMenuFlyoutItem> sourceItems = new();
    private IReadOnlyList<LibraryHubEntry> entries = Array.Empty<LibraryHubEntry>();

    public IReadOnlyList<LibraryHubEntry> Entries => entries;
    public bool IsEmpty => isEmpty;

    public event EventHandler? EntriesRefreshed;
    public event EventHandler? EmptyStateChanged;

    public LibraryHubController(
        IContentHubHost viewModel,
        LibraryHubKind kind,
        LibrarySortField defaultSort,
        FrameworkElement host,
        SemanticZoom zoom,
        ListViewBase zoomedIn,
        ListViewBase zoomedOut,
        FrameworkElement commandBar,
        ProgressRing indexingRing,
        Run? sortByText = null,
        FrameworkElement? header = null,
        ContentUnavailableView? emptyView = null,
        bool defaultGrouped = true)
    {
        this.viewModel = viewModel;
        this.kind = kind;
        sortField = defaultSort;
        grouped = defaultGrouped;
        this.zoom = zoom;
        this.zoomedIn = zoomedIn;
        this.zoomedOut = zoomedOut;
        this.commandBar = commandBar;
        this.indexingRing = indexingRing;
        this.sortByText = sortByText;
        this.header = header;
        this.emptyView = emptyView;

        // Hub pages are cached by the sidebar, so they stay subscribed. A hidden one catches up when it is next shown.
        zoomedIn.Loaded += (_, _) =>
        {
            if (isOutOfDate) RefreshInPlace();
        };
        viewModel.LibraryIndexer.IndexChanged += OnLibraryIndexed;
        viewModel.LibraryIndexer.IndexingStarted += OnIndexingStarted;
        viewModel.LibraryIndexer.IndexingFinished += OnIndexingFinished;
        LibraryHiddenStore.Changed += OnIndexChanged;
        StreamingLibraryStore.Changed += OnIndexChanged;
        LibrarySourceFilterStore.Changed += OnIndexChanged;
        zoom.ViewChangeCompleted += OnViewChangeCompleted;
        ShowIndexingState(viewModel.LibraryIndexer.IsIndexing);
        Refresh();
    }

    /// <summary>
    /// Lets <paramref name="button"/> choose whose songs the page shows: all, this device's, or the streaming
    /// service's. The button shows only while the fused library adds songs.
    /// </summary>
    public void AttachSourceFilter(DropDownButton button, Run label)
    {
        sourceButton = button;
        sourceText = label;
        var flyout = new MenuFlyout();
        var group = $"SourceFilter_{kind}";
        foreach (var filter in Enum.GetValues<LibrarySourceFilter>())
        {
            var item = new RadioMenuFlyoutItem { GroupName = group };
            item.Click += (_, _) => LibrarySourceFilterStore.Set(filter);
            flyout.Items.Add(item);
            sourceItems[filter] = item;
        }
        flyout.Opening += (_, _) => SyncSourceFilter();
        button.Flyout = flyout;
        SyncSourceFilter();
    }

    private void SyncSourceFilter()
    {
        if (sourceButton is null) return;
        var provider = StreamingLibraryStore.ActiveProvider;
        sourceButton.Visibility = provider is null ? Visibility.Collapsed : Visibility.Visible;
        if (provider is not { } service) return;

        foreach (var (filter, item) in sourceItems)
        {
            item.Text = SourceLabel(filter, service);
            item.IsChecked = filter == LibrarySourceFilterStore.Current;
            item.Icon = filter == LibrarySourceFilter.Streaming ? Controls.ServiceIcons.FromLogo(StreamingLogos.For(service)) : null;
        }
        if (sourceText is not null) sourceText.Text = SourceLabel(LibrarySourceFilterStore.Current, service);
    }

    private static string SourceLabel(LibrarySourceFilter filter, StreamingProvider service) => filter switch
    {
        LibrarySourceFilter.Local => Strings.Get("Hub_Source_Local.Text"),
        LibrarySourceFilter.Streaming => StreamingProviderNames.Of(service),
        _ => Strings.Get("Hub_Source_All.Text"),
    };

    public MenuFlyout BuildSortMenu(params (string Label, LibrarySortField Field)[] fields)
    {
        sortLabels = fields.ToDictionary(f => f.Field, f => f.Label);
        sortItems.Clear();
        var flyout = new MenuFlyout();
        var fieldGroup = $"SortField_{kind}";
        foreach (var (label, field) in fields)
        {
            var item = new RadioMenuFlyoutItem { Text = label, GroupName = fieldGroup, IsChecked = field == sortField };
            item.Click += (_, _) => SetSort(field, descending);
            flyout.Items.Add(item);
            sortItems[field] = item;
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        var directionGroup = $"SortDirection_{kind}";
        ascendingItem = new RadioMenuFlyoutItem { Text = Strings.Get("Hub_Sort_Ascending"), GroupName = directionGroup, IsChecked = !descending };
        ascendingItem.Click += (_, _) => SetSort(sortField, false);
        flyout.Items.Add(ascendingItem);
        descendingItem = new RadioMenuFlyoutItem { Text = Strings.Get("Hub_Sort_Descending"), GroupName = directionGroup, IsChecked = descending };
        descendingItem.Click += (_, _) => SetSort(sortField, true);
        flyout.Items.Add(descendingItem);

        flyout.Items.Add(new MenuFlyoutSeparator());
        groupItem = new ToggleMenuFlyoutItem { Text = Strings.Get("Hub_Sort_GroupItems"), IsChecked = grouped };
        groupItem.Click += (_, _) => SetGrouped(groupItem.IsChecked);
        flyout.Items.Add(groupItem);
        flyout.Opening += (_, _) => SyncSortMenu();
        return flyout;
    }

    private void SyncSortMenu()
    {
        foreach (var (field, item) in sortItems) item.IsChecked = field == sortField;
        if (ascendingItem is not null) ascendingItem.IsChecked = !descending;
        if (descendingItem is not null) descendingItem.IsChecked = descending;
        if (groupItem is not null) groupItem.IsChecked = grouped;
    }

    // Adds Small / Medium / Large radio options to a View menu and keeps them in sync with the current size.
    public static void AddCardSizeOptions(MenuFlyout flyout, Func<LibraryCardSize> getSize, Action<LibraryCardSize> setSize)
    {
        flyout.Items.Add(new MenuFlyoutSeparator());
        var items = new List<(LibraryCardSize Size, RadioMenuFlyoutItem Item)>();
        var group = $"CardSize_{Guid.NewGuid():N}";
        foreach (var size in new[] { LibraryCardSize.Small, LibraryCardSize.Medium, LibraryCardSize.Large })
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = Strings.Get($"Hub_CardSize_{size}.Text"),
                GroupName = group,
                IsChecked = size == getSize()
            };
            item.Click += (_, _) =>
            {
                setSize(size);
                foreach (var pair in items) pair.Item.IsChecked = pair.Size == size;
            };
            flyout.Items.Add(item);
            items.Add((size, item));
        }
        flyout.Opening += (_, _) =>
        {
            var current = getSize();
            foreach (var pair in items) pair.Item.IsChecked = pair.Size == current;
        };
    }

    // A view-menu toggle that updates one card setting and then re-applies every card.
    // When otherIsOn is given, turning this off is refused while the other part is also off, so a card always has something to show.
    public static ToggleMenuFlyoutItem CreateDetailToggle(string text, bool isChecked, Action<bool> set, Action applyCards, Func<bool>? otherIsOn = null)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = isChecked };
        item.Click += (_, _) =>
        {
            var value = item.IsChecked;
            if (!value && otherIsOn is not null && !otherIsOn())
            {
                item.IsChecked = true;
                return;
            }
            set(value);
            applyCards();
        };
        return item;
    }

    // Gives each entry the play and open commands its page needs. Existing commands are kept.
    public static void AttachCommands(LibraryHubEntry entry, Action<LibraryHubEntry> play, Action<LibraryHubEntry> open)
    {
        entry.PlayCommand ??= new RelayCommand(() => play(entry));
        entry.OpenCommand ??= new RelayCommand(() => open(entry));
    }

    public void PlayAll() => viewModel.Run(() => viewModel.OpenAsync(entries.SelectMany(e => e.Paths).ToArray(), scanFolder: false));

    public void ShuffleAll() => viewModel.Run(() => viewModel.OpenShuffledAsync(entries.SelectMany(e => e.Paths).ToArray()));

    public void PlayEntry(LibraryHubEntry entry) => viewModel.Run(() => viewModel.OpenAsync(entry.Paths, scanFolder: false));

    // Shows the right-click menu for the item under the pointer.
    public void ShowContextMenu(RightTappedRoutedEventArgs e, UIElement anchor, LibraryHubKind menuKind, Action<LibraryHubEntry>? showAlbum, Action<LibraryHubEntry>? showArtist) =>
        LibraryContextMenu.Show(e, anchor, menuKind, viewModel, showAlbum, showArtist);

    // Wires a detail page to theme and adaptive-colour changes, and removes the settings hook when the page unloads.
    internal static void TrackPageTheme(FrameworkElement page, IPlayerSettings settings, TypedEventHandler<FrameworkElement, object> onThemeChanged, Action<bool> onAdaptiveChanged)
    {
        page.ActualThemeChanged += onThemeChanged;
        settings.AdaptiveAppThemeChanged += onAdaptiveChanged;
        page.Unloaded += (_, _) => settings.AdaptiveAppThemeChanged -= onAdaptiveChanged;
    }

    // Resolves TextFillColorPrimaryBrush for the given theme from MergedDictionaries so runtime theme switches update text colour.
    internal static Windows.UI.Color PrimaryTextColor(ElementTheme actualTheme)
    {
        if (ThemeBrush(actualTheme, "TextFillColorPrimaryBrush") is SolidColorBrush themed)
            return themed.Color;
        var isDark = actualTheme == ElementTheme.Dark
            || (actualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
        return isDark
            ? Windows.UI.Color.FromArgb(255, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(255, 0x1A, 0x1A, 0x1A);
    }

    internal static Brush? ThemeBrush(ElementTheme actualTheme, string key)
    {
        var isDark = actualTheme == ElementTheme.Dark
            || (actualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
        if (FindThemeBrush(Application.Current.Resources, isDark, key) is { } themed)
            return themed;
        return Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;
    }

    private static Brush? FindThemeBrush(ResourceDictionary dict, bool isDark, string key)
    {
        var primaryKey = isDark ? "Dark" : "Light";
        if (TryGetThemeDictionaryBrush(dict, primaryKey, key) is { } primary)
            return primary;
        if (isDark && TryGetThemeDictionaryBrush(dict, "Default", key) is { } def)
            return def;

        for (var i = dict.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (FindThemeBrush(dict.MergedDictionaries[i], isDark, key) is { } mergedBrush)
                return mergedBrush;
        }

        return null;
    }

    private static Brush? TryGetThemeDictionaryBrush(ResourceDictionary dict, string themeKey, string key) =>
        dict.ThemeDictionaries.TryGetValue(themeKey, out var themeObj) &&
        themeObj is ResourceDictionary themeDict &&
        themeDict.TryGetValue(key, out var value)
            ? value as Brush
            : null;

    private const string AlbumArtAnimationKey = "AlbumArtConnectedAnimation";
    private const string AlbumArtBackAnimationKey = "AlbumArtBackConnectedAnimation";

    internal static void PrepareAlbumArt(ListViewBase? list, object item)
    {
        if (list is null || list.ContainerFromItem(item) is not DependencyObject container) return;
        var artElement = FindAlbumArtElement(container);
        if (artElement is null) return;
        var anim = Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView()
            .PrepareToAnimate(AlbumArtAnimationKey, artElement);
        anim.Configuration = new Microsoft.UI.Xaml.Media.Animation.GravityConnectedAnimationConfiguration();
    }

    internal static bool HasPendingAlbumArtAnimation() =>
        Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView()
            .GetAnimation(AlbumArtAnimationKey) is not null;

    internal static void StartAlbumArt(UIElement target)
    {
        var anim = Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView()
            .GetAnimation(AlbumArtAnimationKey);
        anim?.TryStart(target);
    }

    internal static void PrepareBackAlbumArt(UIElement source)
    {
        var anim = Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView()
            .PrepareToAnimate(AlbumArtBackAnimationKey, source);
        anim.Configuration = new Microsoft.UI.Xaml.Media.Animation.DirectConnectedAnimationConfiguration();
    }

    internal static bool TryStartBackAlbumArt(ListViewBase? list, object item)
    {
        var anim = Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView()
            .GetAnimation(AlbumArtBackAnimationKey);
        if (anim is not null && list is not null) Controls.RestingList.Wake(list);
        if (anim is null || list is null || list.ContainerFromItem(item) is not DependencyObject container)
        {
            anim?.Cancel();
            return false;
        }
        var artElement = FindAlbumArtElement(container);
        if (artElement is null)
        {
            anim.Cancel();
            return false;
        }
        return anim.TryStart(artElement);
    }

    internal static void CancelBackAlbumArt() =>
        Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView()
            .GetAnimation(AlbumArtBackAnimationKey)?.Cancel();

    private static UIElement? FindAlbumArtElement(DependencyObject root)
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is Image image && image.Visibility == Visibility.Visible)
                return image;
            if (FindAlbumArtElement(child) is { } nested)
                return nested;
        }
        return null;
    }

    // Shared start of a ContainerContentChanging handler. Hooks card hover once per realised container and
    // returns true only in the phase where the card's content should be loaded.
    public static bool PrepareCard(ContainerContentChangingEventArgs args)
    {
        if (args.Phase != 0) return false;
        if (args.ItemContainer is { Tag: null } container)
        {
            container.Tag = true;
            AttachCardHover(container);
        }
        return true;
    }

    // Shows loaded artwork on a card in place of its placeholder.
    // Square cards are at most 224 wide; the wider video cards ask for more.
    public static void ApplyCover(LibraryCardState card, Uri uri, int decodeWidth = 224)
    {
        ApplyCover(card, uri, decodeWidth, mayRetry: true);
    }

    private static void ApplyCover(LibraryCardState card, Uri uri, int decodeWidth, bool mayRetry)
    {
        var picture = ToBitmap(uri, decodeWidth);
        card.Cover = picture;
        card.PlaceholderVisibility = Visibility.Collapsed;
        if (picture.PixelWidth > 0) return;
        // A picture that cannot be had gives its place back to the placeholder. A dropped connection is often back a
        // moment later, so it is asked for once more.
        picture.ImageFailed += async (_, _) =>
        {
            if (!ReferenceEquals(card.Cover, picture)) return;
            card.Cover = null;
            card.PlaceholderVisibility = card.ArtVisibility;
            card.ArtLoaded = false;
            if (!mayRetry || uri.IsFile) return;
            await Task.Delay(CoverRetryDelay);
            if (card.Cover is null) ApplyCover(card, uri, decodeWidth, mayRetry: false);
        };
    }

    private static readonly TimeSpan CoverRetryDelay = TimeSpan.FromSeconds(3);

    private const int MaxCachedBitmaps = 150;
    private static readonly Dictionary<(string Uri, int Width), BitmapImage> BitmapCache = new();
    private static readonly LinkedList<(string Uri, int Width)> BitmapOrder = new();

    public static BitmapImage ToBitmap(Uri uri, int decodeWidth = 320)
    {
        var key = (uri.AbsoluteUri, decodeWidth);
        if (BitmapCache.TryGetValue(key, out var cached))
            return cached;

        // The size comes before the address, so the picture is never decoded at full size first.
        var bitmap = new BitmapImage
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = decodeWidth,
            UriSource = uri,
        };
        // A failed picture stays failed, so keeping it would leave the cover blank until the app is next started.
        bitmap.ImageFailed += (_, _) =>
        {
            if (BitmapCache.TryGetValue(key, out var kept) && ReferenceEquals(kept, bitmap) && BitmapCache.Remove(key)) BitmapOrder.Remove(key);
        };
        BitmapCache[key] = bitmap;
        BitmapOrder.AddLast(key);
        if (BitmapOrder.Count > MaxCachedBitmaps && BitmapOrder.First is { } oldest)
        {
            BitmapOrder.RemoveFirst();
            BitmapCache.Remove(oldest.Value);
        }
        return bitmap;
    }

    // Fades a card's play button in while the pointer is over the card.
    public static void AttachCardHover(UIElement itemContainer)
    {
        itemContainer.PointerEntered += (_, _) => SetPlayButtonOpacity(itemContainer, 1);
        itemContainer.PointerExited += (_, _) => SetPlayButtonOpacity(itemContainer, 0);
        itemContainer.PointerCanceled += (_, _) => SetPlayButtonOpacity(itemContainer, 0);
    }

    // Fades the PlayButton inside a card in or out. Used by hover handlers that are wired in XAML.
    public static void SetPlayButtonOpacity(object? card, double opacity)
    {
        if (card is not DependencyObject root || FindPlayButton(root) is not { } play) return;
        if (opacity > 0.5) HoverAnimation.FadeIn(play);
        else HoverAnimation.FadeOut(play);
    }

    private static Button? FindPlayButton(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button { Name: "PlayButton" } button) return button;
            if (FindPlayButton(child) is { } nested) return nested;
        }
        return null;
    }

    private void SetSort(LibrarySortField field, bool isDescending)
    {
        sortField = field;
        descending = isDescending;
        SyncSortMenu();
        Refresh();
    }

    private void SetGrouped(bool value)
    {
        grouped = value;
        SyncSortMenu();
        Refresh();
    }

    // The library's items the page was last filled from.
    private IReadOnlyList<IndexedMediaItem>? shownItems;

    private void Refresh()
    {
        isOutOfDate = false;
        shownItems = viewModel.LibraryIndexer.Items;
        entries = LibraryHubEntries.Build(viewModel.HubCatalog, kind, sortField, descending, LibrarySourceFilterStore.Scope);
        foreach (var entry in entries) entry.PlayCommand = new RelayCommand(() => PlayEntry(entry));

        zoom.CanChangeViews = grouped;
        if (grouped)
        {
            var groups = entries
                .GroupBy(GroupKey, StringComparer.OrdinalIgnoreCase)
                .Select(g => new LibraryHubGroup(g.Key, g))
                .ToList();
            var source = new CollectionViewSource { IsSourceGrouped = true, Source = groups };
            zoomedIn.ItemsSource = source.View;
            zoomedOut.ItemsSource = sortField == LibrarySortField.Title ? AlphabetGroups(groups) : groups;
        }
        else
        {
            zoomedIn.ItemsSource = entries;
            zoomedOut.ItemsSource = null;
        }

        if (sortByText is not null) sortByText.Text = SortLabelFor(sortField);
        SyncSourceFilter();
        UpdateLayout();
        EntriesRefreshed?.Invoke(this, EventArgs.Empty);
    }

    // &, # then A-Z for the title sort. Letters with no items are kept so they can be shown disabled.
    private static List<LibraryHubGroup> AlphabetGroups(List<LibraryHubGroup> groups)
    {
        var keys = new[] { "&", "#" }.Concat(Enumerable.Range('A', 26).Select(c => ((char)c).ToString())).ToList();
        return keys
            .Select(key => groups.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase))
                ?? new LibraryHubGroup(key, Array.Empty<LibraryHubEntry>()) { IsEmpty = true })
            .ToList();
    }

    // Header text uses the same name as the menu item for the page, falling back to a readable default.
    private string SortLabelFor(LibrarySortField field) =>
        sortLabels.TryGetValue(field, out var label) ? label : DefaultSortLabel(field);

    private static string DefaultSortLabel(LibrarySortField field) => field switch
    {
        LibrarySortField.Title => Strings.Get("Hub_Sort_Title"),
        LibrarySortField.Album => Strings.Get("Hub_Sort_Album"),
        LibrarySortField.Artist => Strings.Get("Hub_Sort_MainArtist"),
        LibrarySortField.Genre => Strings.Get("Hub_Sort_Genre"),
        LibrarySortField.TrackCount => Strings.Get("Hub_Sort_NumberOfTracks"),
        LibrarySortField.Year => Strings.Get("Hub_Sort_ReleaseYear"),
        LibrarySortField.Created => Strings.Get("Hub_Sort_DateAdded"),
        LibrarySortField.Modified => Strings.Get("Hub_Sort_DateModified"),
        LibrarySortField.Length => Strings.Get("Hub_Sort_Length"),
        _ => field.ToString(),
    };

    // Groups follow the sort field so each header is a range of the sorted list.
    private string GroupKey(LibraryHubEntry entry) => sortField switch
    {
        LibrarySortField.Title => FirstCharacter(entry.Title),
        LibrarySortField.Album => OrUnknown(entry.Album),
        LibrarySortField.Artist => OrUnknown(entry.Artist),
        LibrarySortField.Genre => OrUnknown(entry.Genre),
        LibrarySortField.TrackCount => entry.TrackCountText,
        LibrarySortField.Year => entry.Year == 0 ? UnknownGroup : entry.YearText,
        LibrarySortField.Created => DayKey(entry.Created),
        LibrarySortField.Modified => DayKey(entry.Modified),
        LibrarySortField.Length => entry.LengthText,
        _ => entry.Title,
    };

    private static string FirstCharacter(string text) =>
        text.Length > 0 && char.IsLetter(text[0]) ? char.ToUpperInvariant(text[0]).ToString() : "#";

    private static string UnknownGroup => Strings.Get("Hub_Group_Unknown");

    private static string OrUnknown(string text) => text.Length > 0 ? text : UnknownGroup;

    private static string DayKey(DateTimeOffset date) =>
        date == default ? UnknownGroup : date.ToLocalTime().ToString("yyyy-MM-dd");

    // Picking a group header while zoomed out: once zoomed in, scroll to the first item in that group.
    private void OnViewChangeCompleted(object? sender, SemanticZoomViewChangedEventArgs e)
    {
        if (e.IsSourceZoomedInView || e.DestinationItem.Item is not LibraryHubGroup group || group.Count == 0) return;
        zoomedIn.ScrollIntoView(group[0]);
    }

    // Several changes often come together, and building a large library's page takes long enough to feel, so they are
    // answered once, and only by the page being looked at.
    private void OnIndexChanged(object? sender, EventArgs e)
    {
        isOutOfDate = true;
        zoomedIn.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (isOutOfDate && zoomedIn.IsLoaded) RefreshInPlace();
        });
    }

    // Also raised by a scan that found nothing new, which gives the page nothing to show.
    private void OnLibraryIndexed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(viewModel.LibraryIndexer.Items, shownItems)) OnIndexChanged(sender, e);
    }

    private void RefreshInPlace() => RestingList.KeepPlace(zoomedIn, Refresh);

    private void OnIndexingStarted(object? sender, EventArgs e) =>
        zoomedIn.DispatcherQueue.TryEnqueue(() => ShowIndexingState(true));

    private void OnIndexingFinished(object? sender, EventArgs e) =>
        zoomedIn.DispatcherQueue.TryEnqueue(() => ShowIndexingState(false));

    // While indexing, the command bar is replaced by a progress ring.
    private void ShowIndexingState(bool indexing)
    {
        isIndexing = indexing;
        indexingRing.Visibility = indexing ? Visibility.Visible : Visibility.Collapsed;
        indexingRing.IsActive = indexing;
        UpdateLayout();
    }

    // Empty libraries show the no-content view in place of the command bar, zoom view and title.
    private void UpdateLayout()
    {
        bool empty = entries.Count == 0 && !isIndexing;
        commandBar.Visibility = !isIndexing && !empty ? Visibility.Visible : Visibility.Collapsed;
        zoom.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (header is not null) header.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (emptyView is not null) emptyView.IsOpen = empty;
        if (isEmpty != empty)
        {
            isEmpty = empty;
            EmptyStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
