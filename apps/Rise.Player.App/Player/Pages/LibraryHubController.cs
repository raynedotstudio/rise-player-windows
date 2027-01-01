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
using Rise.App.Player.Helpers;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library;
using Windows.Foundation;

namespace Rise.App.Player;

// Shared state for a music or video Hub page: sorting, semantic-zoom groups, playback and library refresh.
public sealed class LibraryHubController
{
    private readonly IContentHubHost viewModel;
    private readonly FrameworkElement page;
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
    private LibraryGrouping grouping;
    private bool groupsDescend;
    private bool isEmpty = true;
    private Dictionary<LibrarySortField, string> sortLabels = new();
    private readonly Dictionary<LibrarySortField, RadioMenuFlyoutItem> sortItems = new();
    private RadioMenuFlyoutItem? ascendingItem;
    private RadioMenuFlyoutItem? descendingItem;
    private readonly Dictionary<LibraryGrouping, RadioMenuFlyoutItem> groupItems = new();
    private RadioMenuFlyoutItem? groupAscendingItem;
    private RadioMenuFlyoutItem? groupDescendingItem;
    private LibraryFilterMenu? filter;
    private ContentUnavailableView? noMatches;
    private IReadOnlyList<LibraryHubEntry> entries = Array.Empty<LibraryHubEntry>();

    // The entries as they are shown, which is by group when there are any, and where each group begins.
    private IReadOnlyList<LibraryHubEntry> ordered = [];
    private IReadOnlyList<(int First, string Name)> groupStarts = [];
    private object? cardSource;
    private CardLayouts? layouts;
    private bool isInPlace;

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
        page = host;
        this.kind = kind;
        sortField = HubViews.Get($"{kind}.Sort", defaultSort);
        descending = HubViews.IsOn($"{kind}.Descending", false);
        grouping = HubViews.Get($"{kind}.Group", defaultGrouped ? Of(sortField) : LibraryGrouping.None);
        groupsDescend = HubViews.IsOn($"{kind}.GroupDescending", GroupsStartDescending(grouping));
        this.zoom = zoom;
        this.zoomedIn = zoomedIn;
        this.zoomedOut = zoomedOut;
        this.commandBar = commandBar;
        this.indexingRing = indexingRing;
        this.sortByText = sortByText;
        this.header = header;
        this.emptyView = emptyView;

        // A page stays subscribed until the hub closes it. A hidden one catches up when it is next shown.
        // The page is asked, not the list: an empty page hides its list, which then may never count as loaded.
        page.Loaded += (_, _) =>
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

    /// <summary>Stops following the library, which would otherwise keep the page for good.</summary>
    public void Close()
    {
        viewModel.LibraryIndexer.IndexChanged -= OnLibraryIndexed;
        viewModel.LibraryIndexer.IndexingStarted -= OnIndexingStarted;
        viewModel.LibraryIndexer.IndexingFinished -= OnIndexingFinished;
        LibraryHiddenStore.Changed -= OnIndexChanged;
        StreamingLibraryStore.Changed -= OnIndexChanged;
        LibrarySourceFilterStore.Changed -= OnIndexChanged;
        filter?.Close();
    }

    /// <summary>Has the page show its entries as Cover Flow while the user wants that.</summary>
    internal CardLayouts AttachLayouts(UserControl owner, Func<CoverFlowItems> how)
    {
        layouts = new CardLayouts(owner, zoom, zoomedIn, how);
        layouts.Show(cardSource, ordered, groupStarts);
        layouts.IsShown = zoom.Visibility == Visibility.Visible;
        return layouts;
    }

    /// <summary>Gives <paramref name="button"/> the menu that filters the page. What it shows when nothing is left joins <paramref name="page"/>.</summary>
    public void AttachFilter(DropDownButton button, Run label, Grid page)
    {
        filter = new LibraryFilterMenu(kind, button, label, () => viewModel.HubCatalog, RefreshInPlace);
        noMatches = LibraryFilterMenu.AddNoMatchesView(page, Grid.GetRow(zoom), filter.Clear);
        // The kept source filter applies from the start.
        if (filter.IsActive) Refresh();
    }

    public MenuFlyout BuildSortMenu(params (string Label, LibrarySortField Field)[] fields)
    {
        sortLabels = fields.ToDictionary(f => f.Field, f => f.Label);
        sortItems.Clear();
        var flyout = new PageMenu();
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
        flyout.Items.Add(BuildGroupMenu(fields));
        flyout.Preparing += SyncSortMenu;
        return flyout;
    }

    private MenuFlyoutSubItem BuildGroupMenu((string Label, LibrarySortField Field)[] fields)
    {
        groupItems.Clear();
        var menu = new MenuFlyoutSubItem { Text = Strings.Get("Hub_GroupBy") };
        Add(Strings.Get("Hub_GroupBy_None"), LibraryGrouping.None);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (label, field) in fields) Add(label, Of(field));
        if (fields.Any(field => field.Field == LibrarySortField.Year)) Add(Strings.Get("Hub_Filter_Decade"), LibraryGrouping.Decade);
        if (kind != LibraryHubKind.Videos) Add(Strings.Get("Hub_Source"), LibraryGrouping.Source);
        menu.Items.Add(new MenuFlyoutSeparator());
        groupAscendingItem = Direction("Hub_Sort_Ascending", false);
        groupDescendingItem = Direction("Hub_Sort_Descending", true);
        return menu;

        RadioMenuFlyoutItem Direction(string text, bool isDescending)
        {
            var item = new RadioMenuFlyoutItem { Text = Strings.Get(text), GroupName = $"GroupDirection_{kind}", IsChecked = groupsDescend == isDescending };
            item.Click += (_, _) => SetGrouping(grouping, isDescending);
            menu.Items.Add(item);
            return item;
        }

        void Add(string text, LibraryGrouping by)
        {
            var item = new RadioMenuFlyoutItem { Text = text, GroupName = $"GroupBy_{kind}", IsChecked = by == grouping };
            item.Click += (_, _) => SetGrouping(by, GroupsStartDescending(by));
            menu.Items.Add(item);
            groupItems[by] = item;
        }
    }

    private bool GroupsStartDescending(LibraryGrouping by) => LibraryPages.StartsDescending(CoreCall.NameOf(by), sortField, descending);

    // Up to Length, a page is grouped by what it can be sorted by.
    private static LibraryGrouping Of(LibrarySortField field) => Enum.Parse<LibraryGrouping>(field.ToString());

    // While all there is comes from this device, there is one source and nothing to group by it.
    private LibraryGrouping Grouping =>
        grouping == LibraryGrouping.Source && StreamingLibraryStore.Providers.Count == 0 ? LibraryGrouping.None : grouping;

    private void SyncSortMenu()
    {
        foreach (var (field, item) in sortItems) item.IsChecked = field == sortField;
        if (ascendingItem is not null) ascendingItem.IsChecked = !descending;
        if (descendingItem is not null) descendingItem.IsChecked = descending;
        foreach (var (by, item) in groupItems) item.IsChecked = by == Grouping;
        if (groupAscendingItem is not null) (groupAscendingItem.IsChecked, groupAscendingItem.IsEnabled) = (!groupsDescend, Grouping != LibraryGrouping.None);
        if (groupDescendingItem is not null) (groupDescendingItem.IsChecked, groupDescendingItem.IsEnabled) = (groupsDescend, Grouping != LibraryGrouping.None);
        if (groupItems.TryGetValue(LibraryGrouping.Source, out var bySource))
            bySource.Visibility = (StreamingLibraryStore.Providers.Count > 0).ToVisibility();
    }

    // Adds Small / Medium / Large radio options to a View menu and keeps them in sync with the current size.
    public static void AddCardSizeOptions(PageMenu flyout, Func<LibraryCardSize> getSize, Action<LibraryCardSize> setSize)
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
        flyout.Preparing += () =>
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
    public static void AttachCommands(LibraryHubEntry entry, Action<LibraryHubEntry> play, Action<LibraryHubEntry> open) => entry.Attach(play, open);

    public void PlayAll() => viewModel.Run(() => viewModel.OpenAsync(entries.SelectMany(e => e.Paths).ToArray(), scanFolder: false));

    public void ShuffleAll() => viewModel.Run(() => viewModel.OpenShuffledAsync(entries.SelectMany(e => e.Paths).ToArray()));

    public void PlayEntry(LibraryHubEntry entry) => viewModel.Run(() => viewModel.OpenAsync(entry.Paths, scanFolder: false));

    // Shows the right-click menu for the item under the pointer.
    public void ShowContextMenu(RightTappedRoutedEventArgs e, UIElement anchor, LibraryHubKind menuKind, Action<LibraryHubEntry>? showAlbum, Action<LibraryHubEntry>? showArtist) =>
        LibraryContextMenu.Show(e, anchor, menuKind, viewModel, showAlbum, showArtist);

    // Wires a detail page to theme, look and adaptive-colour changes, and removes the settings hooks when the page unloads.
    internal static void TrackPageTheme(FrameworkElement page, IPlayerSettings settings, TypedEventHandler<FrameworkElement, object> onThemeChanged,
        Action<bool> onAdaptiveChanged, Action onLookChanged)
    {
        page.ActualThemeChanged += onThemeChanged;
        settings.AdaptiveAppThemeChanged += onAdaptiveChanged;
        Look.Current.PropertyChanged += OnLook;
        page.Unloaded += (_, _) =>
        {
            settings.AdaptiveAppThemeChanged -= onAdaptiveChanged;
            Look.Current.PropertyChanged -= OnLook;
        };

        void OnLook(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => page.DispatcherQueue.TryEnqueue(() => onLookChanged());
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
        if (artElement is not null) PrepareAlbumArt(artElement);
    }

    internal static void PrepareAlbumArt(UIElement artElement)
    {
        if (Prepare(AlbumArtAnimationKey, artElement) is not { } anim) return;
        anim.Configuration = new Microsoft.UI.Xaml.Media.Animation.GravityConnectedAnimationConfiguration();
    }

    internal static bool HasPendingAlbumArtAnimation() =>
        Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView()
            .GetAnimation(AlbumArtAnimationKey) is not null;

    internal static void StartAlbumArt(UIElement target)
    {
        var anim = Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView()
            .GetAnimation(AlbumArtAnimationKey);
        TryStart(anim, target);
    }

    internal static void PrepareBackAlbumArt(UIElement source)
    {
        if (Prepare(AlbumArtBackAnimationKey, source) is not { } anim) return;
        anim.Configuration = new Microsoft.UI.Xaml.Media.Animation.DirectConnectedAnimationConfiguration();
    }

    // Going back before a page has shown, or once it has left, finds its cover in no window. Asking for an animation from
    // there fails, and leaves WinUI with half an animation that ends the app when it next draws.
    private static Microsoft.UI.Xaml.Media.Animation.ConnectedAnimation? Prepare(string key, UIElement source)
    {
        if (source is not FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 } || !IsInWindow(source)) return null;
        var animation = Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView().PrepareToAnimate(key, source);
        coverTaken = (source, NextFrameAsync());
        return animation;
    }

    // The cover that was last asked for, and when WinUI has taken its picture.
    private static (UIElement Source, Task Drawn)? coverTaken;

    /// <summary>
    /// What to wait for before a page is shown again that a cover flew from. WinUI takes the cover's picture when it next
    /// draws, and refuses the page until then. Null when it can be shown at once.
    /// </summary>
    internal static Task? UntilCoverIsTakenFrom(UIElement page)
    {
        if (coverTaken is not { Drawn.IsCompleted: false } taken) return null;
        for (DependencyObject? part = taken.Source; part is not null; part = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(part))
        {
            if (ReferenceEquals(part, page)) return taken.Drawn;
        }
        return null;
    }

    private static async Task NextFrameAsync()
    {
        var drawn = new TaskCompletionSource();
        void OnRendered(object? sender, object args) => drawn.TrySetResult();
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendered += OnRendered;
        // Making a large page can hold the frame up for a while. A window that is not seen draws nothing at all.
        await Task.WhenAny(drawn.Task, Task.Delay(TimeSpan.FromSeconds(2)));
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendered -= OnRendered;
    }

    private static bool IsInWindow(UIElement element)
    {
        if (element is not FrameworkElement { IsLoaded: true, XamlRoot.Content: { } window }) return false;
        for (DependencyObject? part = element; part is not null; part = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(part))
        {
            if (ReferenceEquals(part, window)) return true;
        }
        return false;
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
        return TryStart(anim, FindAlbumArtElement(container));
    }

    internal static bool TryStartBackAlbumArt(UIElement? artElement) =>
        TryStart(Microsoft.UI.Xaml.Media.Animation.ConnectedAnimationService.GetForCurrentView().GetAnimation(AlbumArtBackAnimationKey), artElement);

    private static bool TryStart(Microsoft.UI.Xaml.Media.Animation.ConnectedAnimation? anim, UIElement? artElement)
    {
        if (artElement is not null && IsInWindow(artElement)) return anim?.TryStart(artElement) == true;
        anim?.Cancel();
        return false;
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
        CardCovers.Follow(args);
        if (args.InRecycleQueue || args.Phase != 0) return false;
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
        card.Picture = (uri, decodeWidth);
        card.Cover = picture;
        card.PlaceholderVisibility = Visibility.Collapsed;
        if (picture.PixelWidth > 0) return;
        // A picture that cannot be had gives its place back to the placeholder. A dropped connection is often back a
        // moment later, so it is asked for once more.
        WhenFailed(picture, card, async (card, failed) =>
        {
            if (!ReferenceEquals(card.Cover, failed)) return;
            card.Picture = null;
            card.Cover = null;
            card.PlaceholderVisibility = card.ArtVisibility;
            card.ArtLoaded = false;
            if (!mayRetry || uri.IsFile) return;
            await Task.Delay(CoverRetryDelay);
            if (card.Cover is null) ApplyCover(card, uri, decodeWidth, mayRetry: false);
        });
    }

    /// <summary>Calls <paramref name="failed"/> if a picture cannot be had. Pictures are kept after the page that showed
    /// them has closed, so they only refer to <paramref name="owner"/> weakly, and the delegate must not capture it.</summary>
    internal static void WhenFailed<T>(BitmapImage picture, T owner, Action<T, BitmapImage> failed) where T : class
    {
        var weak = new WeakReference<T>(owner);
        picture.ImageFailed += (sender, _) =>
        {
            if (weak.TryGetTarget(out var alive)) failed(alive, (BitmapImage)sender);
        };
    }

    private static readonly TimeSpan CoverRetryDelay = TimeSpan.FromSeconds(3);

    // Covers that left the screen are kept for going back to them. A card's takes twenty times the memory of a row's, so
    // what counts is how many pixels they have together.
    private static long cachedPixels;
    private static readonly Dictionary<(string Uri, int Width), BitmapImage> BitmapCache = new();
    private static readonly LinkedList<(string Uri, int Width)> BitmapOrder = new();

    // How long a row or card has to stay before its cover is loaded. A list scrolled fast goes past most of them sooner.
    private static readonly TimeSpan CoverDelay = TimeSpan.FromMilliseconds(70);

    /// <summary>Waits to see whether the list still shows the item there, rather than having been scrolled past it.</summary>
    internal static async Task<bool> StaysAsync(ListViewBase list, DependencyObject container, object item)
    {
        await Task.Delay(CoverDelay);
        return ReferenceEquals(list.ItemFromContainer(container), item);
    }

    internal static Task WaitForCoverAsync() => Task.Delay(CoverDelay);

    internal static bool HasBitmap(Uri uri, int decodeWidth) => BitmapCache.ContainsKey((uri.AbsoluteUri, decodeWidth));

    /// <summary>A service's cover in the size it is shown in, which takes far less to fetch and to decode than the full one.</summary>
    internal static Uri InSize(Uri uri, int width) => CoverSizes.Fit(uri, PixelsAcross(width));

    internal static int PixelsAcross(int width) => (int)Math.Ceiling(width * GetDpiForWindow(App.CurrentWindowHandle) / 96d);

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(IntPtr window);

    // Artists' photos are kept this large.
    private const int LargePixels = 1050;

    /// <summary>
    /// A picture that fills the top of a page, with all the detail there is. It is not kept once its page is gone, as one
    /// takes the room of dozens of covers.
    /// </summary>
    internal static BitmapImage ToLargeBitmap(Uri uri) => new(CoverSizes.Fit(uri, LargePixels));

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
        };
        // A failed picture stays failed, so keeping it would leave the cover blank until the app is next started.
        bitmap.ImageFailed += (_, _) =>
        {
            if (BitmapCache.TryGetValue(key, out var kept) && ReferenceEquals(kept, bitmap)) Forget(key);
        };
        SmallCovers.Show(bitmap, uri, decodeWidth);
        BitmapCache[key] = bitmap;
        BitmapOrder.AddLast(key);
        cachedPixels += PixelsOf(decodeWidth);
        while (cachedPixels > PerformancePlan.Current.CoverPixelsKept && BitmapOrder.First is { } oldest && oldest.Value != key) Forget(oldest.Value);
        return bitmap;
    }

    private static void Forget((string Uri, int Width) key)
    {
        if (!BitmapCache.Remove(key)) return;
        BitmapOrder.Remove(key);
        cachedPixels -= PixelsOf(key.Width);
    }

    // However small, a picture takes the room of about this many pixels besides its own.
    private const long PixelsBesides = 8192;
    private const double GroupHeaderHeight = 44;

    private static long PixelsOf(int width)
    {
        long side = PixelsAcross(width);
        return side * side + PixelsBesides;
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
        if (card is not DependencyObject root) return;
        if (opacity > 0.5 && (card as ContentControl)?.Content is LibraryHubEntry { Card.PlayButtonVisibility: Visibility.Visible } entry) entry.Card.HasPlayButton = true;
        if (FindPlayButton(root) is not { } play) return;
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
        var kept = LibraryPages.AfterSort(new PageGrouping(CoreCall.NameOf(grouping), groupsDescend), sortField, field, isDescending);
        (grouping, groupsDescend) = (Enum.Parse<LibraryGrouping>(kept.By, ignoreCase: true), kept.Descending);
        sortField = field;
        descending = isDescending;
        HubViews.Set($"{kind}.Sort", sortField);
        HubViews.Set($"{kind}.Descending", descending);
        KeepGrouping();
        SyncSortMenu();
        Refresh();
    }

    private void KeepGrouping()
    {
        HubViews.Set($"{kind}.Group", grouping);
        HubViews.Set($"{kind}.GroupDescending", groupsDescend);
    }

    private void SetGrouping(LibraryGrouping by, bool isDescending)
    {
        (grouping, groupsDescend) = (by, isDescending);
        KeepGrouping();
        SyncSortMenu();
        Refresh();
    }

    // The library's items the page was last filled from.
    private IReadOnlyList<IndexedMediaItem>? shownItems;

    private void Refresh()
    {
        isOutOfDate = false;
        shownItems = viewModel.LibraryIndexer.Items;
        entries = LibraryHubEntries.Build(viewModel.HubCatalog, kind, sortField, descending, filter?.Scope);
        Action<LibraryHubEntry> play = PlayEntry;
        foreach (var entry in entries) entry.PlaysWith(play);

        var by = Grouping;
        zoom.CanChangeViews = by != LibraryGrouping.None;
        if (by != LibraryGrouping.None)
        {
            var (groups, letters) = LibraryGroups.Build(entries, by, kind, groupsDescend);
            var source = new CollectionViewSource { IsSourceGrouped = true, Source = groups };
            cardSource = source.View;
            (ordered, groupStarts) = InGroups(groups);
            zoomedOut.ItemsSource = letters ?? groups;
        }
        else
        {
            cardSource = entries;
            (ordered, groupStarts) = (entries, []);
            zoomedOut.ItemsSource = null;
        }

        if (layouts is null) zoomedIn.ItemsSource = cardSource;
        if (sortByText is not null) sortByText.Text = SortLabelFor(sortField);
        filter?.Sync();
        UpdateLayout();
        EntriesRefreshed?.Invoke(this, EventArgs.Empty);
        // Only now, as the page has to say first how its cards look.
        layouts?.Show(cardSource, ordered, groupStarts, isInPlace);
    }

    private static (IReadOnlyList<LibraryHubEntry> Entries, IReadOnlyList<(int First, string Name)> Starts) InGroups(IEnumerable<LibraryHubGroup> groups)
    {
        var (all, starts) = (new List<LibraryHubEntry>(), new List<(int First, string Name)>());
        foreach (var group in groups.Where(group => group.Count > 0))
        {
            starts.Add((all.Count, group.Key));
            all.AddRange(group);
        }
        return (all, starts);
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

    // Picking a group header while zoomed out: once zoomed in, scroll to the first item in that group.
    private void OnViewChangeCompleted(object? sender, SemanticZoomViewChangedEventArgs e)
    {
        if (e.IsSourceZoomedInView || e.DestinationItem.Item is not LibraryHubGroup group || group.Count == 0) return;
        zoomedIn.ScrollIntoView(group[0]);
        // Below where the page turns blurred, together with the group's header.
        zoomedIn.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (zoomedIn.ContainerFromItem(group[0]) is not UIElement first || VisualTreeHelpers.FindDescendant<ScrollViewer>(zoomedIn) is not { } scroller) return;
            var hidden = ScrollEdge.Soft + GroupHeaderHeight - first.TransformToVisual(zoomedIn).TransformPoint(default).Y;
            if (hidden > 0) scroller.ChangeView(null, scroller.VerticalOffset - hidden, null, true);
        });
    }

    // Several changes often come together, and building a large library's page takes long enough to feel, so they are
    // answered once, and only by the page being looked at.
    private void OnIndexChanged(object? sender, EventArgs e)
    {
        isOutOfDate = true;
        zoomedIn.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (isOutOfDate && page.IsLoaded) RefreshInPlace();
        });
    }

    // Also raised by a scan that found nothing new, which gives the page nothing to show.
    private void OnLibraryIndexed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(viewModel.LibraryIndexer.Items, shownItems)) OnIndexChanged(sender, e);
    }

    private void RefreshInPlace()
    {
        isInPlace = true;
        try { RestingList.KeepPlace(zoomedIn, Refresh); }
        finally { isInPlace = false; }
    }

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
        var nothing = entries.Count == 0 && !isIndexing;
        // Filters that leave nothing can be changed again, so the page keeps its bar and title.
        var isFilteredOut = nothing && filter is { IsActive: true } && LibraryHubEntries.Build(viewModel.HubCatalog, kind).Count > 0;
        var empty = nothing && !isFilteredOut;
        if (noMatches is not null) noMatches.IsOpen = isFilteredOut;
        commandBar.Visibility = !isIndexing && !empty ? Visibility.Visible : Visibility.Collapsed;
        if (layouts is not null) layouts.IsShown = !nothing;
        else zoom.Visibility = (!nothing).ToVisibility();
        if (header is not null) header.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (emptyView is not null) emptyView.IsOpen = empty;
        if (isEmpty != empty)
        {
            isEmpty = empty;
            EmptyStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
