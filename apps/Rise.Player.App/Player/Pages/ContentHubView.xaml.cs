using System.ComponentModel;
using Rise.Library.Native;
using CommunityToolkit.WinUI.Animations;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.Library;
using Rise.App.Player.Extensions;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Rise.App.Player.ViewModels;
using Rise.App.Player.Controls;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Hosted by ShellWindow, which owns the window chrome, backdrop and the shared PlayerViewModel.
public sealed partial class ContentHubView : UserControl
{
    private const double MinPaneWidth = 160;
    private const double MaxPaneWidth = 420;
    private const double DefaultPaneWidth = 320;

    private readonly PlayerViewModel playerViewModel;
    private readonly IContentHubHost viewModel;
    private readonly IPlayerSettings hubSettings;
    private readonly Action<ElementTheme> onThemeChanged;
    private SettingsView? settingsView;
    private bool isSuspended;
    private HubSongsPage? hubSongsPage;
    private HubSearchPage? hubSearchPage;
    private HubAlbumsPage? hubAlbumsPage;
    private HubHomePage? hubHomePage;
    private HubExplorePage? hubExplorePage;
    private HubArtistsPage? hubArtistsPage;
    private ElementTheme userTheme = ElementTheme.Default;
    private ElementTheme requestedArtworkTheme = ElementTheme.Default;
    private bool adaptiveThemeRequested;
    // A page as it was shown, with what the title and the sidebar said then.
    private sealed record ShownPage(UserControl Page, string? SidebarTag, string Title, string IconId, string? Glyph, bool HidesTitle);
    private ShownPage? shownPage;
    private readonly Stack<ShownPage> hubBackStack = new();
    private readonly HubMediaBar hubMediaBar;
    private readonly MediaSidebar sidebar;
    private readonly HubLinkResolver links;
    private CancellationTokenSource? linkCts;
    private HubVideosPage? hubVideosPage;
    private HubPlaylistsPage? hubPlaylistsPage;
    private List<SidebarEntry> layout = new();
    private SidebarDevice[] cachedSidebarDevices = [];

    internal Window? TitleBarWindow
    {
        get => HubTitleBar.Window;
        set => HubTitleBar.Window = value!;
    }

    internal ContentHubView(PlayerViewModel playerViewModel, IPlayerSettings hubSettings, PlayerMenus playerMenus, Action<ElementTheme> onThemeChanged)
    {
        this.playerViewModel = playerViewModel;
        viewModel = playerViewModel;
        this.hubSettings = hubSettings;
        this.onThemeChanged = onThemeChanged;
        InitializeComponent();

        links = new HubLinkResolver(viewModel);
        hubMediaBar = new HubMediaBar(playerViewModel, hubSettings, playerMenus);
        hubMediaBar.NowPlayingRequested += (_, _) => NowPlayingRequested?.Invoke(this, EventArgs.Empty);
        hubMediaBar.ShowAlbumRequested += OnShowAlbumRequested;
        hubMediaBar.ShowArtistRequested += OnShowArtistRequested;
        sidebar = new MediaSidebar(playerViewModel, playerMenus, onThemeChanged, SidebarColumn, MoveMediaBarAside) { PlaybackControls = hubMediaBar };
        Grid.SetColumnSpan(sidebar, 2);
        sidebar.ReservedWidthChanged += () => DispatcherQueue.TryEnqueue(FitPane);
        HubNav.Loaded += (_, _) => DispatcherQueue.TryEnqueue(FitPane);
        sidebar.SettingsShownChanged += hubMediaBar.SetSettingsChecked;
        sidebar.PinnedBackdropChanged += width => PinnedBackdropChanged?.Invoke(width);
        Canvas.SetZIndex(sidebar, 98);
        HubArea.Children.Add(sidebar);
        HubArea.SizeChanged += (_, _) => PlaceSidebar();
        hubMediaBar.PlayerActionRequested += (_, action) => sidebar.Toggle(action);
        HubMediaBarHost.Content = hubMediaBar;
        playerViewModel.PropertyChanged += OnPlayerViewModelChanged;

        userTheme = hubSettings.Theme;
        RootGrid.RequestedTheme = userTheme;
        hubSettings.AppThemeChanged += OnAppThemeChanged;
        hubSettings.AdaptiveAppThemeChanged += OnAdaptiveAppThemeSettingChanged;
        hubSettings.WindowGlazeChanged += OnGlazeSettingsChanged;
        layout = HubSidebarStore.LoadLayout();
        HubNav.OpenPaneLength = Math.Clamp(HubSidebarStore.LoadPaneWidth(DefaultPaneWidth), MinPaneWidth, MaxPaneWidth);
        HubNav.DisplayModeChanged += OnDisplayModeChanged;
        HubNav.Expanding += (_, args) => KeepExpanded(args.ExpandingItemContainer, isExpanded: true);
        HubNav.Collapsed += (_, args) => KeepExpanded(args.CollapsedItemContainer, isExpanded: false);
        HubNav.SizeChanged += OnHubNavSizeChanged;
        ApplyDisplayMode(HubNav.DisplayMode);
        HubSidebarStore.LayoutChanged += OnSidebarLayoutChanged;
        viewModel.SavedPlaylistsChanged += OnSavedPlaylistsChanged;
        playerViewModel.ExtensionsReloaded += OnExtensionsReloaded;
        ExtensionRegistry.EventRaised += OnExtensionEventRaised;
        ExtensionHost.Services[PlayerEvents.ArtworkPageColourService] = ApplyArtworkPageColourAsync;
        _ = RefreshDevicesSidebarAsync();
        SongRowControl.ArtistRequested += OnShowArtistRequested;
        SongRowControl.AlbumRequested += OnShowAlbumRequested;
        RebuildSidebar();
        ShowFooter();
        foreach (var item in HubNav.FooterMenuItems.OfType<NavigationViewItem>()) item.ContextFlyout = new MenuFlyout { Items = { CustomiseItem() } };
        playerViewModel.PropertyChanged += OnViewModelPropertyChanged;
        titleRow = new(HubHeader, () => MiddleOfTitle) { When = ButtonsAreBesideTitle };
        var first = SidebarItems(HubNav.MenuItems).FirstOrDefault();
        ShowTitle(first?.Content?.ToString(), first?.Tag as string ?? "home");
        ShowHome();
        ApplyLook();
        Look.Current.PropertyChanged += OnLookChanged;
        PlayerSettingsStore.Instance.Changed += OnSettingChanged;
        ExploreSource.Changed += OnExploreSourceChanged;
        ShowStartPage();
        playerViewModel.Run(playerViewModel.EnsureLibraryIndexAsync);
        // Something may already be playing when the hub is first opened.
        Loaded += OnFirstLoaded;
    }

    // The page chosen for the start, if the sidebar has it. Home is already there for when it does not.
    private void ShowStartPage()
    {
        var settings = PlayerSettingsStore.Instance;
        if (HubStart.Page(settings.Choice(SettingKey.HubStartPage), settings.Choice(SettingKey.HubLastPage)) is { } page
            && FindSidebarItem(page) is { } item) HubNav.SelectedItem = item;
    }

    private void OnLookChanged(object? sender, PropertyChangedEventArgs e)
    {
        ApplyLook();
        OnGlazeSettingsChanged();
    }

    private void ApplyLook()
    {
        HubMediaBarHost.MaxWidth = Look.Current.BarIsFullWidth ? double.PositiveInfinity : MediaBarWidth;
        PlaceSidebar();
        foreach (var part in new UIElement[] { HomeContent, HubFrame })
        {
            Implicit.SetShowAnimations(part, Motion.IsOn ? (ImplicitAnimationSet)RootGrid.Resources["HubFadeInAnimation"] : null);
            Implicit.SetHideAnimations(part, Motion.IsOn ? (ImplicitAnimationSet)RootGrid.Resources["HubFadeOutAnimation"] : null);
        }
        ApplyPaneMode();
    }

    private const double MediaBarWidth = 800;
    private const double CompactPaneFrom = 701;
    private const double OpenPaneFrom = 800;

    // The menu goes by the width of the window, but a pinned sidebar takes its part of that from the page.
    private void FitPane()
    {
        // Off screen the menu cannot change how it shows. It is fitted again as the hub comes back.
        if (!HubNav.IsLoaded) return;
        var compact = CompactPaneFrom + sidebar.ReservedWidth;
        var open = OpenPaneFrom + sidebar.ReservedWidth;
        // The menu looks at both after each change, so the first never passes the second.
        var fits = open <= HubNav.ExpandedModeThresholdWidth || Try(() => HubNav.ExpandedModeThresholdWidth = open);
        fits &= Try(() => HubNav.CompactModeThresholdWidth = compact);
        fits &= Try(() => HubNav.ExpandedModeThresholdWidth = open);
        if (fits) return;

        // It keeps the new widths, but only a change of its size makes it use them now.
        var margin = HubNav.Margin;
        HubNav.Margin = new Thickness(margin.Left, margin.Top, margin.Right + 1, margin.Bottom);
        HubNav.UpdateLayout();
        HubNav.Margin = margin;

        // Changing how the menu shows in answer to a new width can fail inside WinUI.
        static bool Try(Action change)
        {
            try
            {
                change();
                return true;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return false;
            }
        }
    }

    private void ApplyPaneMode()
    {
        var iconsOnly = PlayerSettingsStore.Instance.Choice(SettingKey.HubPane) == "Icons";
        HubNav.PaneDisplayMode = iconsOnly ? NavigationViewPaneDisplayMode.LeftCompact : NavigationViewPaneDisplayMode.Auto;
        if (iconsOnly) HubNav.IsPaneOpen = false;
    }

    // The icon of Explore is that of the service it shows.
    private void OnExploreSourceChanged()
    {
        if (FindSidebarItem("explore") is { } item) item.Icon = SidebarIcons.Create("explore");
        if (titleIconId == "explore") ShowTitleIcon();
    }

    private void OnSettingChanged(string key)
    {
        if (key == SettingKey.HubPane) ApplyPaneMode();
        else if (key == SettingKey.HubPlaylistsInPane) RebuildSidebar();
        else if (key == SettingKey.HubColourfulIcons)
        {
            RebuildSidebar();
            ShowFooter();
        }
        else if (key == SettingKey.HubTitleIcon) ShowTitleIcon();
        else if (key == SettingKey.HubButtonsBesideTitle) titleRow.When = ButtonsAreBesideTitle;
    }

    private void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        // The pane is only there once the navigation view's template is. Watching all of it would include the pages.
        if (VisualTreeHelpers.FindDescendant<FrameworkElement>(HubNav, static part => part.Name == "PaneRoot") is { } pane)
            SidebarGrabber.ShowOnHover(PaneSplitter, pane, SavePaneWidth);
        Loaded -= OnFirstLoaded;
        SetMediaBarVisible(ShouldShowMediaBar());
        viewModel.Run(LoadProfileAsync);
    }

    private SettingsView CreateSettings() => new(playerViewModel, onThemeChanged, compactSidebar: false, showTitle: false);

    // Raised when the user asks for now playing. The shell shows its player in place of the hub.
    internal event EventHandler? NowPlayingRequested;

    /// <summary>Raised with the width pinned lyrics give their own background, or 0.</summary>
    internal event Action<double>? PinnedBackdropChanged;

    /// <summary>True while the hub is the page on screen, so its sidebar shows the queue and lyrics.</summary>
    internal void SetOwnsSidebar(bool owns) => sidebar.SetActive(owns);

    internal bool HasOpenPanel => sidebar.IsOpen;

    /// <inheritdoc cref="MediaSidebar.IsHeld" />
    internal void HoldPanels(bool hold) => sidebar.IsHeld = hold;

    internal void ToggleSidebar(HubPlayerAction page) => sidebar.Toggle(page);

    // The lyrics can stay open beside these, so changes to them are seen as they are made.
    internal void ShowLyricsSettings()
    {
        NavigateToSidebarSettings();
        settingsView?.ShowLyricsSettings();
    }

    private void PlaceSidebar()
    {
        var room = HubArea.ActualWidth;
        sidebar.Place(room, CurrentMediaBarInset(), (room - Math.Min(HubMediaBarHost.MaxWidth, room - 32)) / 2);
    }

    // The media bar is centred, so it moves half as far as the room it is centred in has changed.
    private IEnumerable<SettleAnimation.Track> MoveMediaBarAside(double lost)
    {
        if (HubMediaBarHost.Visibility == Visibility.Visible) yield return sidebar.Motion.ShiftX(HubMediaBarHost, lost / 2);
    }

    // Unhooks the hub from the shared view model while the shell shows now playing, so it stops reacting to playback.
    internal void Suspend()
    {
        isSuspended = true;
        playerViewModel.PropertyChanged -= OnPlayerViewModelChanged;
        playerViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        hubSettings.AppThemeChanged -= OnAppThemeChanged;
        hubSettings.AdaptiveAppThemeChanged -= OnAdaptiveAppThemeSettingChanged;
        hubSettings.WindowGlazeChanged -= OnGlazeSettingsChanged;
        HubSidebarStore.LayoutChanged -= OnSidebarLayoutChanged;
        viewModel.SavedPlaylistsChanged -= OnSavedPlaylistsChanged;
        hubMediaBar.Suspend();
        HubMediaBarHost.Visibility = Visibility.Collapsed;
    }

    // Rehooks the hub to the shared view model when the shell returns to it.
    internal void Resume()
    {
        isSuspended = false;
        playerViewModel.PropertyChanged += OnPlayerViewModelChanged;
        playerViewModel.PropertyChanged += OnViewModelPropertyChanged;
        hubSettings.AppThemeChanged += OnAppThemeChanged;
        hubSettings.AdaptiveAppThemeChanged += OnAdaptiveAppThemeSettingChanged;
        hubSettings.WindowGlazeChanged += OnGlazeSettingsChanged;
        HubSidebarStore.LayoutChanged += OnSidebarLayoutChanged;
        viewModel.SavedPlaylistsChanged += OnSavedPlaylistsChanged;
        hubMediaBar.Resume();
        SetMediaBarVisible(ShouldShowMediaBar());
        _ = playerViewModel.RefreshDiscAvailabilityAsync();
    }

    // Unsubscribes from shared services and events. Called by the shell when it closes.
    internal void Shutdown()
    {
        hubMediaBar.Suspend();
        playerViewModel.PropertyChanged -= OnPlayerViewModelChanged;
        playerViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        hubSettings.AppThemeChanged -= OnAppThemeChanged;
        hubSettings.AdaptiveAppThemeChanged -= OnAdaptiveAppThemeSettingChanged;
        hubSettings.WindowGlazeChanged -= OnGlazeSettingsChanged;
        HubSidebarStore.LayoutChanged -= OnSidebarLayoutChanged;
        viewModel.SavedPlaylistsChanged -= OnSavedPlaylistsChanged;
        SongRowControl.ArtistRequested -= OnShowArtistRequested;
        SongRowControl.AlbumRequested -= OnShowAlbumRequested;
        Look.Current.PropertyChanged -= OnLookChanged;
        PlayerSettingsStore.Instance.Changed -= OnSettingChanged;
        ExploreSource.Changed -= OnExploreSourceChanged;
        profile?.Close();
        linkCts?.Cancel();
        linkCts?.Dispose();
        linkCts = null;
        HubNav.DisplayModeChanged -= OnDisplayModeChanged;
        HubNav.SizeChanged -= OnHubNavSizeChanged;
        playerViewModel.ExtensionsReloaded -= OnExtensionsReloaded;
        ExtensionRegistry.EventRaised -= OnExtensionEventRaised;
        ExtensionHost.Services.Remove(PlayerEvents.ArtworkPageColourService);
        SavePaneWidth();
    }

    private void OnSidebarLayoutChanged() => RebuildSidebar();

    private void OnSavedPlaylistsChanged() => DispatcherQueue.TryEnqueue(RebuildSidebar);

    private void OnExtensionsReloaded() => DispatcherQueue.TryEnqueue(() => _ = RefreshDevicesSidebarAsync());

    private void OnExtensionEventRaised(string eventName, JsonElement? payload)
    {
        switch (eventName)
        {
            case "devices.changed":
                DispatcherQueue.TryEnqueue(() => _ = RefreshDevicesSidebarAsync());
                break;
            case "devices.navigateDetails":
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (ExtensionRegistry.ViewOf(ExtensionRegistry.DevicesExtensionId, "devices.details") is UserControl view)
                        ShowHubContent(view, pushCurrent: true, hideHubTitle: true);
                });
                break;
            case "devices.navigateBack":
                DispatcherQueue.TryEnqueue(GoBack);
                break;
        }
    }

    private async System.Threading.Tasks.Task RefreshDevicesSidebarAsync()
    {
        if (!ExtensionRegistry.HasDevices)
        {
            cachedSidebarDevices = [];
            RebuildSidebar();
            return;
        }

        var json = await ExtensionRegistry.Invoke(ExtensionRegistry.DevicesExtensionId, "devices.list");
        cachedSidebarDevices = json is { } list ? SidebarDevice.Read(list) : [];
        RebuildSidebar();
    }

    private void OnAppThemeChanged(ElementTheme theme)
    {
        userTheme = theme;
        if (!hubSettings.AdaptiveAppTheme || !adaptiveThemeRequested) RootGrid.RequestedTheme = theme;
    }

    // The artist or album page asks for a theme matching its artwork. It is only applied when adaptive theme is on.
    private void OnAdaptiveAppThemeRequested(ElementTheme theme)
    {
        adaptiveThemeRequested = true;
        requestedArtworkTheme = theme;
        if (hubSettings.AdaptiveAppTheme) RootGrid.RequestedTheme = theme;
    }

    private void ClearAdaptiveTheme()
    {
        adaptiveThemeRequested = false;
        RootGrid.RequestedTheme = userTheme;
    }

    private void OnAdaptiveAppThemeSettingChanged(bool enabled)
    {
        RootGrid.RequestedTheme = enabled && adaptiveThemeRequested ? requestedArtworkTheme : userTheme;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IContentHubHost.HasAudioCd) or nameof(IContentHubHost.HasDvd) or nameof(IContentHubHost.HasBluRay))
            DispatcherQueue.TryEnqueue(RebuildSidebar);
    }

    // Set while the menu is rebuilt so the selection change it causes does not reload the current page.
    private bool rebuildingSidebar;

    private string shownSidebar = string.Empty;

    // All that the items are made from.
    private string DescribeSidebar()
    {
        var text = new System.Text.StringBuilder();
        text.Append(viewModel.HasAudioCd).Append(viewModel.HasDvd).Append(viewModel.HasBluRay).Append(SidebarIcons.AreColourful)
            .Append(PlayerSettingsStore.Instance.IsOn(SettingKey.HubPlaylistsInPane));
        foreach (var (entry, group) in SidebarLayout.All(layout))
        {
            text.Append('\n').Append(group).Append('|').Append(entry.Id).Append(entry.Visible);
            if (entry.Group is { } own) text.Append(own.ShowHeader).Append(own.Collapsible).Append(own.Name);
        }
        foreach (var playlist in viewModel.SavedPlaylists)
            text.Append('\n').Append(playlist.FilePath).Append('|').Append(playlist.Name).Append(PlaylistStore.Instance.IsFavourites(playlist));
        foreach (var device in cachedSidebarDevices) text.Append('\n').Append(device);
        return text.ToString();
    }

    private void RebuildSidebar()
    {
        layout = HubSidebarStore.LoadLayout();
        // This is called several times as the app starts.
        var described = DescribeSidebar();
        if (described == shownSidebar)
        {
            // The same playlists can have other songs now.
            foreach (var playlist in viewModel.SavedPlaylists)
                if (sidebarPlaylists.ContainsKey(PlaylistTagPrefix + playlist.FilePath)) sidebarPlaylists[PlaylistTagPrefix + playlist.FilePath] = playlist;
            return;
        }
        shownSidebar = described;
        var selected = HubNav.SelectedItem as NavigationViewItem;
        var selectedTag = selected?.Tag as string;
        var onFooter = selected != null && HubNav.FooterMenuItems.Contains(selected);

        rebuildingSidebar = true;
        try
        {
            BuildSidebarItems();
            if (onFooter) return;
            var kept = FindSidebarItem(selectedTag);
            if (kept != null)
            {
                HubNav.SelectedItem = kept;
                return;
            }
        }
        finally
        {
            rebuildingSidebar = false;
        }

        // A device being updated restarts, so it drops out of the list for a while. Its page must stay open.
        if (IsDevicePageShown) return;

        // The selected item was hidden, so move to the first visible item and show its page.
        var fallback = SidebarItems(HubNav.MenuItems).FirstOrDefault(item => item.SelectsOnInvoked);
        if (fallback != null) HubNav.SelectedItem = fallback;
    }

    // The items that stay are kept, and with them what is selected and folded open.
    private readonly Rise.App.Player.Controls.MenuParts sidebarParts = new();

    private void BuildSidebarItems()
    {
        sidebarPlaylists.Clear();
        sidebarDevices.Clear();
        sidebarGroups.Clear();
        var items = new List<object>();
        AddEntries(items, layout);
        sidebarParts.Fill(HubNav.MenuItems, items);
        sidebarParts.Apply();
    }

    // The menu of an item says where it can still be moved to, so it is always made again.
    private NavigationViewItem TakeItem(string tag, string look, out bool isChanged)
    {
        var item = sidebarParts.Take<NavigationViewItem>(tag, $"{look}|{SidebarIcons.AreColourful}", out isChanged);
        item.Tag = tag;
        return item;
    }

    private NavigationViewItemSeparator TakeSeparator(string before) =>
        sidebarParts.Take<NavigationViewItemSeparator>("line:" + before, "", out _);

    // A group with nothing to show is left out, so the one for devices is only there while something is plugged in.
    private void AddEntries(List<object> to, List<SidebarEntry> entries)
    {
        var isAfterGroup = false;
        foreach (var entry in entries.Where(entry => entry.Visible))
        {
            if (entry.Group is { Collapsible: false } group)
            {
                var inside = new List<object>();
                AddEntries(inside, group.Items);
                if (inside.Count == 0) continue;
                if (to.Count > 0) to.Add(TakeSeparator(entry.Id));
                if (group.ShowHeader)
                {
                    var header = sidebarParts.Take<NavigationViewItemHeader>("header:" + entry.Id, "", out _);
                    header.Content = SidebarPage.TitleOf(entry);
                    to.Add(header);
                }
                foreach (var item in inside) to.Add(item);
                isAfterGroup = true;
                continue;
            }

            List<NavigationViewItem> items = entry.Group is null ? ItemsFor(entry.Id) : CreateGroup(entry) is { } folding ? [folding] : [];
            if (items.Count == 0) continue;
            // Otherwise what follows a group would look like a part of it.
            if (isAfterGroup) to.Add(TakeSeparator(entry.Id));
            isAfterGroup = false;
            foreach (var item in items) to.Add(item);
        }
    }

    // What a page of the layout is in the sidebar just now. The devices are each an item of their own.
    private List<NavigationViewItem> ItemsFor(string id) => id switch
    {
        "devices" => [.. cachedSidebarDevices.Select(CreateDevice)],
        "cd" when !viewModel.HasAudioCd => [],
        "dvd" when !viewModel.HasDvd => [],
        _ => [CreateItem(id)],
    };

    // Finds a top-level or playlist child item by its tag, so a selected playlist survives a sidebar rebuild.
    private NavigationViewItem? FindSidebarItem(string? tag)
    {
        if (tag is null) return null;
        return SidebarItems(HubNav.MenuItems).FirstOrDefault(item => (string?)item.Tag == tag);
    }

    // Every item with those inside it, but for the groups that fold away: those have no page.
    private IEnumerable<NavigationViewItem> SidebarItems(IEnumerable<object> items)
    {
        foreach (var item in items.OfType<NavigationViewItem>())
        {
            if (!IsGroup(item)) yield return item;
            foreach (var inner in SidebarItems(item.MenuItems)) yield return inner;
        }
    }

    // The groups that fold away, which have no page.
    private readonly HashSet<NavigationViewItem> sidebarGroups = [];

    private bool IsGroup(NavigationViewItem item) => sidebarGroups.Contains(item);

    // Null while there is nothing in it to show.
    private NavigationViewItem? CreateGroup(SidebarEntry entry)
    {
        var inside = new List<object>();
        AddEntries(inside, entry.Group!.Items);
        if (inside.Count == 0) return null;
        var title = SidebarPage.TitleOf(entry);
        var group = TakeItem(entry.Id, title, out var isChanged);
        if (isChanged)
        {
            group.Content = title;
            group.Icon = SidebarIcons.Create(entry.Id);
            group.SelectsOnInvoked = false;
        }
        group.ContextFlyout = BuildItemMenu(entry);
        sidebarParts.Fill(group.MenuItems, inside, () => group.IsExpanded = entry.Group.Expanded);
        sidebarGroups.Add(group);
        return group;
    }

    // A group opens as it was left. While the pane shows only icons its pages open beside it, which says nothing about that.
    private void KeepExpanded(NavigationViewItemBase? container, bool isExpanded)
    {
        if (rebuildingSidebar || !HubNav.IsPaneOpen || container is not NavigationViewItem item || !IsGroup(item)) return;
        if (SidebarLayout.Find(layout, (string)item.Tag)?.Group is not { } group || group.Expanded == isExpanded) return;
        group.Expanded = isExpanded;
        HubSidebarStore.SaveLayout(layout);
    }

    // Saved playlists appear as children of the Playlists item. Keyed by sidebar tag so selection can find them.
    private readonly Dictionary<string, SavedPlaylist> sidebarPlaylists = new();
    private const string PlaylistTagPrefix = "playlist:";
    private const string AddPlaylistTag = "action:addPlaylist";
    private readonly Dictionary<string, SidebarDevice> sidebarDevices = new();
    private const string DeviceTagPrefix = "device:";

    private void AddPlaylistChildren(NavigationViewItem playlistsItem, bool isNew)
    {
        var inside = new List<object>();
        if (PlayerSettingsStore.Instance.IsOn(SettingKey.HubPlaylistsInPane))
        {
            var add = TakeItem(AddPlaylistTag, "", out var isChanged);
            if (isChanged)
            {
                add.Content = Strings.Get("Playlists_NewTitle.Text");
                add.SelectsOnInvoked = false;
                add.Icon = SidebarIcons.Create(SidebarIcons.Add);
            }
            inside.Add(add);
            if (viewModel.SavedPlaylists.Count > 0) inside.Add(TakeSeparator(PlaylistTagPrefix));
        }

        // What was in it before is taken out when nothing is to be.
        var isOpened = isNew || playlistsItem.MenuItems.Count == 0;
        if (inside.Count > 0)
            foreach (var playlist in viewModel.SavedPlaylists)
            {
                var tag = PlaylistTagPrefix + playlist.FilePath;
                // The same file can be listed twice, and an item can be in the menu once.
                if (!sidebarPlaylists.TryAdd(tag, playlist)) continue;
                var icon = PlaylistStore.Instance.IsFavourites(playlist) ? SidebarIcons.Favourites : "playlists";
                var item = TakeItem(tag, $"{playlist.Name}|{icon}", out var isChanged);
                if (isChanged)
                {
                    item.Content = playlist.Name;
                    item.Icon = SidebarIcons.Create(icon);
                }
                inside.Add(item);
            }
        sidebarParts.Fill(playlistsItem.MenuItems, inside, () => { if (isOpened && inside.Count > 0) playlistsItem.IsExpanded = true; });
    }

    private NavigationViewItem CreateItem(string id)
    {
        var entry = SidebarLayout.Find(layout, id)!;
        var title = id == "dvd" ? Strings.Get(viewModel.HasBluRay ? "ContentHub_BluRay.Content" : "ContentHub_Dvd.Content") : SidebarPage.TitleOf(entry);
        var item = TakeItem(id, title, out var isChanged);
        if (isChanged)
        {
            item.Content = title;
            item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            item.Icon = SidebarIcons.Create(id);
            // A video disc opens in the player and has no page of its own.
            item.SelectsOnInvoked = id != "dvd";
        }
        item.ContextFlyout = BuildItemMenu(entry);
        if (id == "playlists") AddPlaylistChildren(item, isChanged);
        return item;
    }

    private NavigationViewItem CreateDevice(SidebarDevice device)
    {
        var tag = DeviceTagPrefix + device.Id;
        sidebarDevices[tag] = device;
        var item = TakeItem(tag, device.ToString(), out var isChanged);
        if (!isChanged) return item;

        var row = CreateSidebarActionRow(
            device.Name,
            Icons.Eject,
            Strings.Get("Devices_Eject"),
            Eject);

        var icon = !string.IsNullOrWhiteSpace(device.IconPath) && System.IO.File.Exists(device.IconPath)
            ? new ImageIcon { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(device.IconPath)) }
            : SidebarIcons.Create(SidebarIcons.Device, glyph: device.Glyph);

        item.Content = row;
        item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        item.Icon = icon;
        item.ContextFlyout = new MenuFlyout { Items = { EjectItem(Eject), new MenuFlyoutSeparator(), CustomiseItem() } };
        return item;

        async void Eject() => await ExtensionRegistry.Invoke(ExtensionRegistry.DevicesExtensionId, "devices.eject",
            JsonSerializer.SerializeToElement(new IdPayload(device.Id), AppJsonContext.Default.IdPayload));
    }

    private static MenuFlyoutItem EjectItem(Action eject) => MenuItem(Strings.Get("Devices_Eject"), Icons.Eject, true, eject);

    private static Grid CreateSidebarActionRow(string title, string glyph, string tooltip, Action onClick)
    {
        var row = new Grid
        {
            ColumnSpacing = 8,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var actionBtn = new Button
        {
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon { Glyph = glyph, FontSize = 12 },
        };
        ToolTipService.SetToolTip(actionBtn, tooltip);
        actionBtn.Click += (_, _) => onClick();

        Grid.SetColumn(label, 0);
        Grid.SetColumn(actionBtn, 1);
        row.Children.Add(label);
        row.Children.Add(actionBtn);
        return row;
    }

    private MenuFlyout BuildItemMenu(SidebarEntry entry)
    {
        var id = entry.Id;
        var parent = SidebarLayout.GroupOf(layout, id);
        var siblings = SidebarLayout.ItemsOf(layout, parent);
        var index = siblings.IndexOf(entry);
        var last = siblings.Count - 1;

        var flyout = new MenuFlyout();
        if (id is "cd" or "dvd")
        {
            flyout.Items.Add(EjectItem(() => viewModel.Run(() => viewModel.EjectDiscAsync(isVideo: id == "dvd"))));
            flyout.Items.Add(new MenuFlyoutSeparator());
        }
        flyout.Items.Add(MenuItem(Strings.Get("SidebarMenu_MoveTop.Text"), "\uE898", index > 0, () => EditSidebar(id, SidebarEdit.Top)));
        flyout.Items.Add(MenuItem(Strings.Get("SidebarMenu_MoveUp.Text"), "\uE70E", index > 0, () => EditSidebar(id, SidebarEdit.Up)));
        flyout.Items.Add(MenuItem(Strings.Get("SidebarMenu_MoveDown.Text"), "\uE70D", index < last, () => EditSidebar(id, SidebarEdit.Down)));
        flyout.Items.Add(MenuItem(Strings.Get("SidebarMenu_MoveBottom.Text"), "\uE896", index < last, () => EditSidebar(id, SidebarEdit.Bottom)));
        flyout.Items.Add(new MenuFlyoutSeparator());
        // For a group that is all of it, and for a page the group it is in, if any.
        if (entry.Group is null) flyout.Items.Add(MenuItem(Strings.Get("SidebarMenu_Unpin.Text"), "\uE77A", true, () => EditSidebar(id, SidebarEdit.Hide)));
        var section = entry.Group is null ? parent : id;
        if (section != SidebarLayout.Root)
            flyout.Items.Add(MenuItem(Strings.Get("SidebarMenu_RemoveSection.Text"), "\uF166", true, () => EditSidebar(section, SidebarEdit.Hide)));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(CustomiseItem());
        return flyout;
    }

    private MenuFlyoutItem CustomiseItem() => MenuIcons.Item(Strings.Get("SidebarMenu_Customise.Text"), Icons.Customise,
        () => _ = SettingsView.OpenAloneAsync(SettingsGroup.Sidebar, XamlRoot, playerViewModel));

    private static MenuFlyoutItem MenuItem(string text, string glyph, bool enabled, Action onClick)
    {
        var mi = new MenuFlyoutItem
        {
            Text = text,
            Icon = MenuIcons.Create(glyph),
            IsEnabled = enabled,
        };
        mi.Click += (_, _) => onClick();
        return mi;
    }

    // Saving raises SidebarLayoutChanged, which rebuilds the menu.
    private void EditSidebar(string id, SidebarEdit edit)
    {
        if (SidebarLayoutEditor.Apply(layout, id, edit) is not { } edited) return;
        layout = edited;
        HubSidebarStore.SaveLayout(layout);
    }

    // ---- The bottom of the sidebar ----

    private const double AvatarSize = 24;

    private ProfileViewModel? profile;
    private Flyout? profileFlyout;

    // Waits for the sign-ins to be read, as that can take a moment and the window is just opening.
    private async Task LoadProfileAsync()
    {
        await Task.Run(() => StreamingSessionStore.SignedIn);
        _ = Profile;
    }

    private ProfileViewModel Profile
    {
        get
        {
            if (profile is not null) return profile;
            profile = new ProfileViewModel(new StreamingAuthService(() => XamlRoot), new UiDispatcher(DispatcherQueue));
            profile.Changed += ShowProfile;
            // The panel closes as the user signs in or out, so what goes wrong is said here.
            profile.Accounts.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(StreamingServicesSettingsViewModel.ErrorMessage) && profile.Accounts.ErrorMessage is { Length: > 0 } error)
                    viewModel.ShowStatusNotice(error);
            };
            return profile;
        }
    }

    private void ShowFooter()
    {
        SettingsItem.Icon = SidebarIcons.Create(SidebarIcons.Settings);
        ShowProfile();
    }

    // The name and picture of who is signed in, once they are known.
    private void ShowProfile()
    {
        var title = Strings.Get("ContentHub_Profile.Content");
        var shown = profile?.Shown;
        ProfileItem.Content = shown?.Title ?? title;
        AutomationProperties.SetName(ProfileItem, shown is null ? title : $"{title}, {shown.Title}");
        var icon = SidebarIcons.Create(SidebarIcons.Profile);
        icon.Margin = new Thickness((AvatarSize - 16) / 2);
        ProfileItem.Icon = icon;
        if (shown?.PictureAddress is { } picture) _ = ShowAvatarAsync(shown, picture);
    }

    private async Task ShowAvatarAsync(ProfileEntry of, Uri address)
    {
        try
        {
            var picture = await RoundPicture.LoadAsync(address, (int)Math.Ceiling(AvatarSize * (XamlRoot?.RasterizationScale ?? 1)));
            // Someone else may be signed in by now.
            if (profile?.Shown != of || of.PictureAddress != address) return;
            ProfileItem.Icon = new ImageIcon { Source = picture, Width = AvatarSize, Height = AvatarSize };
        }
        // The icon stays when the picture cannot be had.
        catch (Exception ex) { AppLog.Append("streaming.log", $"Could not show the profile picture: {ex.Message}"); }
    }

    private void OpenProfile()
    {
        profileFlyout ??= new Flyout { Content = new ProfilePanel(Profile, () => profileFlyout?.Hide()), Placement = FlyoutPlacementMode.TopEdgeAlignedLeft };
        profileFlyout.ShowAt(ProfileItem);
    }

    private void SavePaneWidth() => HubSidebarStore.SavePaneWidth(HubNav.OpenPaneLength);

    private void OnDisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args) => ApplyDisplayMode(args.DisplayMode);

    private void OnHubNavSizeChanged(object sender, SizeChangedEventArgs e) => ApplyDisplayMode(HubNav.DisplayMode);

    // The resize handle only makes sense while the pane is expanded beside the content.
    private void ApplyDisplayMode(NavigationViewDisplayMode mode)
    {
        var expanded = mode == NavigationViewDisplayMode.Expanded;
        PaneSplitter.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        // Minimal padding applies only when neither the expanded nor the compact pane is shown.
        var minimal = mode == NavigationViewDisplayMode.Minimal;
        HubContentHost.Padding = (Thickness)RootGrid.Resources[minimal ? "HubContentMinimalPadding" : "HubContentPadding"];
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (rebuildingSidebar) return;
        if (args.SelectedItemContainer is not NavigationViewItem { Tag: string tag } item) return;

        if (sidebarDevices.TryGetValue(tag, out var device))
        {
            shownSidebarTag = tag;
            ShowTitle(device.Name, SidebarIcons.Device, device.Glyph);
            hubBackStack.Clear();
            _ = ExtensionRegistry.Invoke(ExtensionRegistry.DevicesExtensionId, "devices.openDevice", JsonSerializer.SerializeToElement(new IdPayload(device.Id), AppJsonContext.Default.IdPayload));
            return;
        }

        // Home covers the device page without closing it. Any other page replaces it.
        if (tag != "home" && AskToLeaveDevice() is { } leaving)
        {
            _ = SelectOnceAllowedAsync(leaving, tag);
            return;
        }
        shownSidebarTag = tag;
        if (HubStart.IsPage(tag)) PlayerSettingsStore.Instance.Put(SettingKey.HubLastPage, tag);

        ShowTitle(item.Content?.ToString(), tag);
        // Settings are only visited. Back returns from them to the page before, and to them from the page after.
        if (tag != "settings" && !IsSettingsShown) hubBackStack.Clear();

        if (sidebarPlaylists.TryGetValue(tag, out var playlist))
        {
            ShowHubContent(WireCollectionPage(new CollectionDetailsPage(viewModel, hubSettings, playlist)));
            return;
        }

        switch (tag)
        {
            case "home":
                ShowHome();
                break;
            case "settings":
                ShowSettings();
                break;
            case "search":
                ShowHubPage(ref hubSearchPage, CreateSearchPage);
                hubSearchPage?.FocusSearch();
                break;
            case "explore":
                ShowHubPage(ref hubExplorePage, CreateExplorePage);
                break;
            case "songs":
                ShowHubPage(ref hubSongsPage, CreateSongsPage);
                break;
            case "albums":
                ShowHubPage(ref hubAlbumsPage, CreateAlbumsPage);
                break;
            case "artists":
                ShowHubPage(ref hubArtistsPage, CreateArtistsPage);
                break;
            case "videos":
                ShowHubPage(ref hubVideosPage, () => new HubVideosPage(viewModel, hubSettings));
                break;
            case "playlists":
                ShowHubPage(ref hubPlaylistsPage, CreatePlaylistsPage);
                break;
            case "cd":
                viewModel.OpenAudioCdCommand.Execute(null);
                break;
            case AddPlaylistTag:
                CreateNewPlaylist();
                break;
        }
    }

    private string? shownSidebarTag;

    private bool IsDevicePageShown =>
        HubFrame.Content is { } page && ReferenceEquals(page, ExtensionRegistry.ViewOf(ExtensionRegistry.DevicesExtensionId, "devices.details"));

    // Closing a device's page stops a firmware update, so the device extension may ask the user first. Null when the
    // page can be left at once, which is the usual case.
    private Task<bool>? AskToLeaveDevice()
    {
        if (!IsDevicePageShown) return null;
        var answer = ConfirmLeaveDeviceAsync();
        return answer is { IsCompletedSuccessfully: true, Result: true } ? null : answer;
    }

    /// <summary>False when the user chose to stay so a device can finish updating.</summary>
    internal static async Task<bool> ConfirmLeaveDeviceAsync() =>
        await ExtensionRegistry.Invoke(ExtensionRegistry.DevicesExtensionId, "devices.confirmLeave") is not { ValueKind: JsonValueKind.False };

    // Shows a page now, or once the user has agreed to leave the device page.
    private void LeaveDevice(Action showPage)
    {
        if (AskToLeaveDevice() is not { } leaving) showPage();
        else viewModel.Run(async () =>
        {
            if (await leaving) showPage();
        });
    }

    // The menu stays on the open page while the user is asked, and moves only if they agree.
    private async Task SelectOnceAllowedAsync(Task<bool> leaving, string tag)
    {
        // The menu cannot be changed from inside its own selection event.
        DispatcherQueue.TryEnqueue(() => SelectWithoutOpening(shownSidebarTag));
        if (await leaving && FindMenuItem(tag) is { } item) HubNav.SelectedItem = item;
    }

    private NavigationViewItem? FindMenuItem(string? tag) =>
        FindSidebarItem(tag) ?? HubNav.FooterMenuItems.OfType<NavigationViewItem>().FirstOrDefault(item => (string?)item.Tag == tag);

    private void SelectWithoutOpening(string? tag)
    {
        rebuildingSidebar = true;
        try { HubNav.SelectedItem = FindMenuItem(tag); }
        finally { rebuildingSidebar = false; }
        shownSidebarTag = tag;
    }

    private void CreateNewPlaylist() => viewModel.Run(() => NewPlaylistDialog.CreateAsync(XamlRoot, viewModel));

    private void OnNavItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer is not NavigationViewItem { Tag: string tag }) return;

        switch (tag)
        {
            case "profile":
                OpenProfile();
                break;
            case "dvd" when viewModel.IsInsertedVideoDiscOpen:
                NowPlayingRequested?.Invoke(this, EventArgs.Empty);
                break;
            // Another page can be open over the settings, with the sidebar still on them.
            case "settings" when shownSidebarTag == "settings" && !IsSettingsShown:
                ShowSettings();
                break;
            case "dvd":
                viewModel.OpenDvdCommand.Execute(null);
                break;
            // Reads the disc again when its page is already open. Otherwise selecting the item opens it.
            case "cd" when shownSidebarTag == "cd":
                viewModel.OpenAudioCdCommand.Execute(null);
                break;
            case AddPlaylistTag:
                CreateNewPlaylist();
                break;
        }
    }

    private void OnTitleBarBackClick(object sender, RoutedEventArgs e) => GoBack();

    private void OnTitleBarPaneClick(object sender, RoutedEventArgs e) => HubNav.IsPaneOpen = !HubNav.IsPaneOpen;

    private void GoBack()
    {
        if (hubBackStack.Count > 0) LeaveDevice(GoBackToPreviousPage);
        else GoHome();
    }

    private void GoBackToPreviousPage()
    {
        // Only an album's cover flies back to the album it was opened from.
        var outgoingAlbum = HubFrame.Content is CollectionDetailsPage { Album: not null } albumPage ? albumPage : null;
        if (!hubBackStack.TryPop(out var shown)) return;
        var target = shown.Page;
        if (outgoingAlbum is not null && target is HubAlbumsPage or HubArtistDetailsPage or CollectionDetailsPage)
            LibraryHubController.PrepareBackAlbumArt(outgoingAlbum.AlbumArtElement);
        if (shown.SidebarTag != shownSidebarTag) SelectWithoutOpening(shown.SidebarTag);
        ShowTitle(shown.Title, shown.IconId, shown.Glyph);
        ShowHubContent(target, pushCurrent: false, forward: false, hideHubTitle: shown.HidesTitle, backConnectedAlbum: outgoingAlbum?.Album);
    }

    private void GoHome()
    {
        var home = FindSidebarItem("home");
        if (home != null && !ReferenceEquals(HubNav.SelectedItem, home))
            HubNav.SelectedItem = home;
        else
            ShowHome();
    }

    private object? emptyAwareContent;
    private bool hubTitleAllowed = true;

    private void ShowHome()
    {
        hubBackStack.Clear();
        ClearArtistTint();
        ClearAdaptiveTheme();
        SetEmptyAwareContent(null);
        if (hubHomePage is null)
        {
            hubHomePage = new HubHomePage(viewModel, hubSettings);
            hubHomePage.ShowAlbumRequested += OnShowAlbumRequested;
            hubHomePage.ShowArtistRequested += OnShowArtistRequested;
        }
        hubHomePage.Refresh();
        HomeHost.Content = hubHomePage;
        ShowChrome(homeVisible: true);
        UpdateBackButton();
        ApplyCurrentPageBottomInset(CurrentMediaBarInset());
        PlayPageTransition(hubHomePage, forward: false);
    }

    private void SetEmptyAwareContent(object? content)
    {
        if (emptyAwareContent is IHubEmptyAware oldPage) oldPage.EmptyStateChanged -= OnHubPageEmptyStateChanged;
        emptyAwareContent = content;
        if (content is IHubEmptyAware newPage) newPage.EmptyStateChanged += OnHubPageEmptyStateChanged;
    }

    private void OnHubPageEmptyStateChanged(object? sender, EventArgs e) => UpdateHubTitleVisibility();

    private const double TitleIconSize = 34;
    private const double TitleIconGap = 12;
    // How tall capitals are for the size of the text, which is nearly the same in all fonts.
    private const double CapitalHeight = 0.7;

    // What the icon beside the title is of, and the glyph for it where it has one of its own.
    private string titleIconId = "home";
    private string? titleGlyph;

    private void ShowTitle(string? title, string iconId, string? glyph = null)
    {
        HubTitle.Text = title ?? string.Empty;
        titleIconId = iconId;
        titleGlyph = glyph;
        ShowTitleIcon();
    }

    // The middle of the capitals. Where those are in the line is different for each font.
    private double MiddleOfTitle => HubTitle.BaselineOffset - HubTitle.FontSize * CapitalHeight / 2;

    private readonly Rise.App.Player.Controls.TitleRow titleRow;

    private static Rise.App.Player.Controls.ButtonsBesideTitle ButtonsAreBesideTitle =>
        Enum.Parse<Rise.App.Player.Controls.ButtonsBesideTitle>(PlayerSettingsStore.Instance.Choice(SettingKey.HubButtonsBesideTitle));

    private void OnHubTitleSizeChanged(object sender, SizeChangedEventArgs e)
    {
        HubTitleIcon.Margin = new Thickness(0, MiddleOfTitle - TitleIconSize / 2, TitleIconGap, 0);
    }

    private void ShowTitleIcon()
    {
        var choice = PlayerSettingsStore.Instance.Choice(SettingKey.HubTitleIcon);
        var isShown = choice != "None";
        HubTitleIcon.Child = isShown ? SidebarIcons.Create(titleIconId, TitleIconSize, choice == "Colourful", titleGlyph) : null;
        HubTitleIcon.Visibility = isShown.ToVisibility();
    }

    private void UpdateHubTitleVisibility()
    {
        var empty = emptyAwareContent is IHubEmptyAware { IsLibraryEmpty: true };
        HubHeader.Visibility = (hubTitleAllowed && !empty).ToVisibility();
    }

    private bool ShouldShowMediaBar() => playerViewModel.HasMedia || playerViewModel.IsBusy;

    // The bottom bar appears as soon as media is requested or loaded, so an idle hub keeps its full content area.
    private void OnPlayerViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PlayerViewModel.HasMedia) or nameof(PlayerViewModel.IsBusy))) return;
        DispatcherQueue.TryEnqueue(() => SetMediaBarVisible(ShouldShowMediaBar()));
    }

    // Shows the mini bar with its slide-in, or slides it out and collapses it when nothing is playing or loading.
    private void SetMediaBarVisible(bool visible)
    {
        // Asked for just before now playing covered the hub, where the bar would animate its cover unseen.
        if (visible && isSuspended) return;
        if (visible)
        {
            if (HubMediaBarHost.Visibility == Visibility.Visible) return;
            HubMediaBarHost.Visibility = Visibility.Visible;
            UpdateHubPagesBottomMargin();
            hubMediaBar.PlayEnterAnimation();
            return;
        }
        if (HubMediaBarHost.Visibility != Visibility.Visible) return;
        ApplyCurrentPageBottomInset(0);
        hubMediaBar.PlayExitAnimation(() => HubMediaBarHost.Visibility = Visibility.Collapsed);
    }

    /// <summary>Where the cover in the media bar is in the window, if there is one.</summary>
    internal Windows.Foundation.Rect? CoverPlace => HubMediaBarHost.Visibility == Visibility.Visible ? hubMediaBar.CoverPlace : null;

    internal void SlideMediaBarOut(Action? onCompleted = null)
    {
        if (HubMediaBarHost.Visibility != Visibility.Visible)
        {
            onCompleted?.Invoke();
            return;
        }
        hubMediaBar.PlayExitAnimation(() =>
        {
            if (HubMediaBarHost.Visibility == Visibility.Visible)
                HubMediaBarHost.Visibility = Visibility.Collapsed;
            onCompleted?.Invoke();
        });
    }

    internal void SlideMediaBarIn(int beginMs = 0)
    {
        if (!ShouldShowMediaBar()) return;
        HubMediaBarHost.Visibility = Visibility.Visible;
        UpdateHubPagesBottomMargin();
        hubMediaBar.PlayEnterAnimation(beginMs, forceReset: true);
    }

    private void OnHubMediaBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (HubMediaBarHost.Visibility == Visibility.Visible)
            UpdateHubPagesBottomMargin();
    }

    private double CurrentMediaBarInset()
    {
        if (HubMediaBarHost.Visibility != Visibility.Visible) return 0;
        var height = HubMediaBarHost.ActualHeight > 0 ? HubMediaBarHost.ActualHeight : hubMediaBar.ActualHeight;
        return height > 0 ? height + 16 : 0;
    }

    private void UpdateHubPagesBottomMargin()
    {
        ApplyCurrentPageBottomInset(CurrentMediaBarInset());
        PlaceSidebar();
    }

    private Rise.App.Player.Controls.ScrollEdge? scrollEdge;
    private Rise.App.Player.Controls.ScrollEdge? menuEdge;

    // Told of every page change, as each page has its own inset.
    private void ApplyCurrentPageBottomInset(double inset)
    {
        Rise.App.Player.Controls.HubScrollInset.Apply(CurrentPage(), inset);
        scrollEdge ??= new(ScrolledAway, moving: titleRow.Moving);
        scrollEdge.Follow(CurrentPage());
        titleRow.Follow(hubTitleAllowed ? CurrentPage() as UserControl : null);
        menuEdge ??= new(MenuScrolledAway, Rise.App.Player.Controls.ScrollEdgePlace.Open);
        menuEdge.Follow(HubNav);
    }

    // Home is shown outside HubFrame, so the page on screen is one or the other.
    private object? CurrentPage() => HomeContent.Visibility == Visibility.Visible ? HomeHost.Content : HubFrame.Content;

    private void NavigateToSidebarSettings()
    {
        var settingsItem = HubNav.FooterMenuItems.OfType<NavigationViewItem>()
            .Concat(HubNav.MenuItems.OfType<NavigationViewItem>())
            .FirstOrDefault(item => string.Equals(item.Tag as string, "settings", StringComparison.Ordinal));
        if (settingsItem is not null && !ReferenceEquals(HubNav.SelectedItem, settingsItem))
        {
            HubNav.SelectedItem = settingsItem;
            return;
        }
        ShowSettings();
    }

    private void ShowSettings() => LeaveDevice(ShowSettingsPage);

    private void ShowSettingsPage()
    {
        ShowTitle(Strings.Get("Settings_Title.Text"), SidebarIcons.Settings);
        settingsView ??= CreateSettings();
        // A device's page may be closed once it is left.
        ReplaceHubContent(settingsView, pushCurrent: !IsDevicePageShown, forward: true, hideHubTitle: false, backConnectedAlbum: null);
    }

    private bool IsSettingsShown => HubFrame.Visibility == Visibility.Visible && HubFrame.Content is SettingsView;

    private HubArtistsPage CreateArtistsPage()
    {
        var page = new HubArtistsPage(viewModel, hubSettings);
        page.ArtistOpened += (_, entry) => OpenArtistPage(entry.Title);
        page.PageOf = entry => CreateArtistPage(entry.Title, isUnderCovers: true);
        page.ArtistInfoRequested += (_, name) => OpenArtistPage(name, scrollToInfo: true);
        return page;
    }

    /// <summary>
    /// Opens the page of someone a song credits when the library has music by them. Most writers and producers have
    /// none, so for the rest a search for the name shows what there is.
    /// </summary>
    internal void ShowPerson(string name)
    {
        if (viewModel.HubCatalog?.Person(name) is { } artist)
        {
            OpenArtistPage(artist);
            return;
        }
        // A page of its own, so Back returns here and the sidebar's search keeps what was typed in it.
        var search = CreateSearchPage();
        search.SearchFor(name);
        ShowHubContent(search, pushCurrent: true);
    }

    // serviceArtist is the artist on the streaming service the request came from, when it came from one.
    private void OpenArtistPage(string artistName, bool scrollToInfo = false, StreamingArtistRef? serviceArtist = null)
    {
        var details = CreateArtistPage(artistName, serviceArtist);
        if (scrollToInfo) details.ShowArtistInfoOnLoad();
        ShowHubContent(details, pushCurrent: true);
    }

    // Below Cover Flow the page is only part of one, so the window does not take its colour.
    private HubArtistDetailsPage CreateArtistPage(string artistName, StreamingArtistRef? serviceArtist = null, bool isUnderCovers = false)
    {
        var details = new HubArtistDetailsPage(viewModel, hubSettings, artistName, viewModel.LibraryIndexer.Items, serviceArtist, isUnderCovers);
        details.ConcertOpened += (_, concert) => OpenConcertPage(concert);
        details.ArtistOpened += (_, name) => OpenArtistPage(name);
        details.AlbumOpened += (_, album) => OpenAlbumPage(album);
        details.PlaylistOpened += (_, playlist) => OpenStreamingPlaylistPage(playlist);
        details.ShowAlbumRequested += OnShowAlbumRequested;
        if (isUnderCovers) return details;
        details.TintRequested += (_, color) => SetArtistTint(color, details.IsTinted);
        details.AppThemeRequested += (_, theme) => OnAdaptiveAppThemeRequested(theme);
        return details;
    }

    private void OpenConcertPage(StreamingHomeItem concert)
    {
        var page = new HubConcertPage(viewModel, hubSettings, concert);
        page.TintRequested += (_, color) => SetArtistTint(color, page.IsTinted);
        page.AppThemeRequested += (_, theme) => OnAdaptiveAppThemeRequested(theme);
        page.ConcertOpened += (_, other) => OpenConcertPage(other);
        page.ArtistOpened += (_, artist) => OpenArtistPage(artist.Name, serviceArtist: artist);
        ShowHubContent(page, pushCurrent: true);
    }

    private HubExplorePage CreateExplorePage()
    {
        var page = new HubExplorePage(viewModel);
        page.ConcertOpened += (_, concert) => OpenConcertPage(concert);
        page.AlbumOpened += (_, album) => OpenAlbumPage(album);
        page.PlaylistOpened += (_, playlist) => OpenStreamingPlaylistPage(playlist);
        page.ShowAlbumRequested += OnShowAlbumRequested;
        page.ShowArtistRequested += OnShowArtistRequested;
        return page;
    }

    private HubSongsPage CreateSongsPage()
    {
        var page = new HubSongsPage(viewModel);
        page.ShowAlbumRequested += OnShowAlbumRequested;
        page.ShowArtistRequested += OnShowArtistRequested;
        return page;
    }

    private HubSearchPage CreateSearchPage()
    {
        var page = new HubSearchPage(viewModel, hubSettings);
        page.AlbumOpened += (_, album) => OpenAlbumPage(album);
        page.ArtistOpened += (_, name) => OpenArtistPage(name);
        page.PlaylistOpened += (_, playlist) => OpenStreamingPlaylistPage(playlist);
        page.ShowAlbumRequested += OnShowAlbumRequested;
        page.ShowArtistRequested += OnShowArtistRequested;
        return page;
    }

    private HubPlaylistsPage CreatePlaylistsPage()
    {
        var page = new HubPlaylistsPage(viewModel);
        page.PlaylistOpened += (_, playlist) => OpenPlaylistPage(playlist);
        page.StreamingPlaylistOpened += (_, playlist) => OpenStreamingPlaylistPage(playlist);
        page.PageOf = card =>
            card.Playlist is { } saved ? WireCollectionPage(new CollectionDetailsPage(viewModel, hubSettings, saved), isUnderCovers: true)
            : card.Streamed is { } streamed ? WireCollectionPage(new CollectionDetailsPage(viewModel, hubSettings, streamed), isUnderCovers: true)
            : null;
        return page;
    }

    private void OpenPlaylistPage(SavedPlaylist playlist) =>
        ShowHubContent(WireCollectionPage(new CollectionDetailsPage(viewModel, hubSettings, playlist)), pushCurrent: true);

    // A streaming service's playlist opens read-only in the playlist page; it is not added to the user's playlists.
    private void OpenStreamingPlaylistPage(StreamingHomeItem playlist) =>
        ShowHubContent(WireCollectionPage(new CollectionDetailsPage(viewModel, hubSettings, playlist)), pushCurrent: true);

    // Every album, playlist and disc page is wired here, so each one's links open and each tints the window from
    // its covers.
    private CollectionDetailsPage WireCollectionPage(CollectionDetailsPage details, bool isUnderCovers = false)
    {
        details.AlbumOpened += (_, album) => OpenAlbumPage(album);
        details.ArtistOpened += (_, name) => OpenArtistPage(name);
        details.ShowAlbumRequested += OnShowAlbumRequested;
        details.ShowArtistRequested += OnShowArtistRequested;
        if (isUnderCovers)
        {
            details.ShowUnderCovers();
            return details;
        }
        details.TintRequested += (_, color) => SetArtistTint(color, details.IsTinted);
        details.AppThemeRequested += (_, theme) => OnAdaptiveAppThemeRequested(theme);
        return details;
    }

    private HubAlbumsPage CreateAlbumsPage()
    {
        var page = new HubAlbumsPage(viewModel, hubSettings);
        page.PageOf = album => WireCollectionPage(new CollectionDetailsPage(viewModel, hubSettings, album), isUnderCovers: true);
        page.AlbumOpened += (_, album) => OpenAlbumPage(album);
        page.ShowArtistRequested += OnShowArtistRequested;
        return page;
    }

    private void OpenAlbumPage(LibraryHubEntry album) =>
        ShowHubContent(WireCollectionPage(new CollectionDetailsPage(viewModel, hubSettings, album)), pushCurrent: true);

    private HubAudioCdPage? audioCdPage;

    private HubAudioCdPage AudioCdPage
    {
        get
        {
            if (audioCdPage is null)
            {
                audioCdPage = new HubAudioCdPage();
                audioCdPage.DiscReady += (_, disc) => ShowAudioCd(disc);
            }
            return audioCdPage;
        }
    }

    // Opens the audio CD page before the disc has been read. The disc's album page then takes its place, unless the
    // user has gone to another page by then.
    internal void ShowAudioCdPage()
    {
        AudioCdPage.ShowReading();
        var cdItem = FindSidebarItem("cd");
        if (cdItem != null && !ReferenceEquals(HubNav.SelectedItem, cdItem)) SelectWithoutOpening("cd");
        hubBackStack.Clear();
        ShowHubContent(AudioCdPage, hideHubTitle: true);
    }

    internal void SetAudioCd(AudioCdDisc disc) => AudioCdPage.SetDisc(disc);

    internal void SetAudioCdUnavailable(string message) => AudioCdPage.ShowUnavailable(message);

    // Shows a physical audio CD using the same album page as library albums.
    private void ShowAudioCd(AudioCdDisc disc)
    {
        var (album, tracks) = LibraryHubEntries.FromAudioCd(disc);
        var details = WireCollectionPage(new CollectionDetailsPage(viewModel, hubSettings, album, tracks, disc));
        details.RipSettingsRequested += (_, _) =>
        {
            NavigateToSidebarSettings();
            settingsView?.ShowCdRippingOptions();
        };
        ShowHubContent(details);
    }

    // Every Show album and Show artist menu item, and a song row's album and artist links, end here, so they all
    // open the same page for the same item.
    private void OnShowAlbumRequested(object? sender, LibraryHubEntry item) => ShowAlbumOf(item);

    private void OnShowArtistRequested(object? sender, LibraryHubEntry item) => ShowArtistOf(item);

    // Opens the album a song is on: the library's when the library has it, otherwise the song's streaming service's.
    internal void ShowAlbumOf(LibraryHubEntry song) => FollowLink(
        token => links.FindAlbumAsync(song, token),
        OpenAlbumPage,
        miss => miss == LinkMiss.NotInLibrary ? "Hub_ShowAlbum_NotInLibrary.Text" : "Hub_ShowAlbum_NotFound.Text");

    // Opens the artist of a song or album, or the artist a streaming service's artist item names.
    internal void ShowArtistOf(LibraryHubEntry item) => FollowLink(
        token => links.FindArtistAsync(item, token),
        artist => OpenArtistPage(artist.Name!, serviceArtist: artist.Service),
        _ => "Hub_ShowArtist_NotFound.Text");

    // Finds where a link leads, then opens it, or says why it leads nowhere. A newer request replaces one still
    // waiting on a streaming service, and an answer that arrives after the user has gone to another page is dropped
    // instead of pulling them away from it.
    private void FollowLink<T>(Func<CancellationToken, Task<(T? Target, LinkMiss Miss)>> find, Action<T> open, Func<LinkMiss, string> notFoundKey) where T : class
    {
        linkCts?.Cancel();
        linkCts?.Dispose();
        linkCts = new CancellationTokenSource();
        var token = linkCts.Token;
        var from = CurrentPage();
        viewModel.Run(async () =>
        {
            var link = await find(token);
            if (token.IsCancellationRequested || !ReferenceEquals(from, CurrentPage())) return;
            if (link.Target is { } target) open(target);
            else viewModel.ShowStatusNotice(Strings.Get(notFoundKey(link.Miss)));
        });
    }

    private void ShowHubPage<T>(ref T? page, Func<T> create) where T : UserControl
    {
        page ??= create();
        ShowHubContent(page);
    }

    private void ShowHubContent(UserControl content, bool pushCurrent = false, bool forward = true, bool hideHubTitle = false, LibraryHubEntry? backConnectedAlbum = null)
    {
        if (ReferenceEquals(HubFrame.Content, content)) ShowPage();
        else LeaveDevice(ShowPage);

        void ShowPage() => ReplaceHubContent(content, pushCurrent, forward, hideHubTitle, backConnectedAlbum);
    }

    private void ReplaceHubContent(UserControl content, bool pushCurrent, bool forward, bool hideHubTitle, LibraryHubEntry? backConnectedAlbum)
    {
        // Home is shown outside HubFrame, so a page opened from Home pushes nothing and Back returns to Home
        // instead of whatever HubFrame last showed.
        if ((pushCurrent || forward && IsSettingsShown) && HubFrame.Visibility == Visibility.Visible &&
            shownPage is { } current && ReferenceEquals(HubFrame.Content, current.Page) && !ReferenceEquals(current.Page, content))
            hubBackStack.Push(current);
        shownPage = new(content, shownSidebarTag, HubTitle.Text, titleIconId, titleGlyph, hideHubTitle);
        HubFrame.Content = content;
        if (content is not (HubArtistDetailsPage or HubConcertPage)) ClearArtistTint();
        if (content is not (HubArtistDetailsPage or CollectionDetailsPage or HubConcertPage)) ClearAdaptiveTheme();
        if (!forward)
        {
            if (content is HubArtistDetailsPage artistPage) artistPage.RestoreWindowThemeAndTint();
            else if (content is CollectionDetailsPage albumPage) albumPage.RestoreWindowThemeAndTint();
            else if (content is HubConcertPage concertPage) concertPage.RestoreWindowThemeAndTint();
        }
        SetEmptyAwareContent(content);
        hubTitleAllowed = !hideHubTitle && content is not (HubArtistDetailsPage or CollectionDetailsPage or HubSearchPage or HubConcertPage);
        ShowChrome(homeVisible: false, showHubTitle: hubTitleAllowed);
        UpdateHubTitleVisibility();
        UpdateBackButton();
        ApplyCurrentPageBottomInset(CurrentMediaBarInset());
        PlayPageTransition(content, forward, backConnectedAlbum);
    }

    private void UpdateBackButton() => HubTitleBar.IsBackButtonVisible = hubBackStack.Count > 0 || HubFrame.Visibility == Visibility.Visible;

    // Switches between the home area and the hub frame. Detail pages have their own large title, so the hub title is hidden for them.
    private void ShowChrome(bool homeVisible, bool showHubTitle = true)
    {
        ShowArea(homeVisible);
        hubTitleAllowed = showHubTitle;
        HubHeader.Visibility = showHubTitle ? Visibility.Visible : Visibility.Collapsed;
    }

    // Long enough for one area to have faded into the other.
    private static readonly TimeSpan AreaTime = TimeSpan.FromSeconds(2);

    // The area that is not shown is taken out of the window, so that its lists can rest (see RestingList).
    private async void ShowArea(bool homeVisible)
    {
        FrameworkElement shown = homeVisible ? HomeContent : HubFrame;
        FrameworkElement hidden = homeVisible ? HubFrame : HomeContent;
        // Not Parent, which is empty until the hub is first in the window.
        if (!HubPagesContainer.Children.Contains(shown)) HubPagesContainer.Children.Insert(homeVisible ? 0 : HubPagesContainer.Children.Count, shown);
        shown.Visibility = Visibility.Visible;
        hidden.Visibility = Visibility.Collapsed;
        await Task.Delay(AreaTime);
        if (hidden.Visibility == Visibility.Collapsed) HubPagesContainer.Children.Remove(hidden);
    }

    // The sidebar's pages are large, and making one again can be felt. The last few stay for a while, so going between them is
    // instant, and so do those that Back leads to. How many depends on the performance setting.
    private static readonly TimeSpan PageKeptTime = TimeSpan.FromMinutes(3);
    private readonly List<UserControl> recentPages = new();
    private DispatcherQueueTimer? pageTimer;

    private void ClosePagesSoon(FrameworkElement opened)
    {
        if (opened is UserControl page)
        {
            recentPages.Remove(page);
            recentPages.Add(page);
        }
        if (pageTimer is null)
        {
            pageTimer = DispatcherQueue.CreateTimer();
            pageTimer.IsRepeating = false;
            pageTimer.Tick += (_, _) => CloseUnusedPages();
        }
        pageTimer.Stop();
        if (!PerformancePlan.Current.ClosesPages)
        {
            MemoryTrimmer.TrimSoon();
            return;
        }
        pageTimer.Interval = PerformancePlan.Current.PageCloseDelay;
        pageTimer.Start();
    }

    private void CloseUnusedPages()
    {
        // First all but the last few, and those as well if nothing else is opened for some time.
        var isLast = pageTimer!.Interval == PageKeptTime;
        var kept = isLast ? 0 : PerformancePlan.Current.PagesKept;
        if (recentPages.Count > kept) recentPages.RemoveRange(0, recentPages.Count - kept);
        if (!isLast)
        {
            pageTimer.Interval = PageKeptTime;
            pageTimer.Start();
        }
        // Home covers the last page without closing it. A device's page is its extension's to close.
        if (HomeContent.Visibility == Visibility.Visible && !IsDevicePageShown &&
            !(HubFrame.Content is UserControl covered && recentPages.Contains(covered)))
        {
            HubFrame.Content = null;
            shownPage = null;
        }
        Close(ref hubSongsPage);
        Close(ref hubAlbumsPage);
        Close(ref hubArtistsPage);
        Close(ref hubVideosPage);
        Close(ref hubPlaylistsPage);
        Close(ref settingsView);
        if (hubExplorePage is { } explore && !IsInUse(explore)) explore.Rest();
        MemoryTrimmer.TrimSoon();

        bool IsInUse(UserControl page) => 
            ReferenceEquals(HubFrame.Content, page) || hubBackStack.Any(shown => ReferenceEquals(shown.Page, page)) || recentPages.Contains(page);

        void Close<T>(ref T? page) where T : UserControl, IHubPage
        {
            if (page is null || IsInUse(page)) return;
            page.Close();
            page = null;
        }
    }

    // Slides the incoming page in from the side it is navigating toward, with a fade.
    private void PlayPageTransition(FrameworkElement content, bool forward, LibraryHubEntry? backConnectedAlbum = null)
    {
        // Every page change ends here, so the page that has just gone can be freed.
        MemoryTrimmer.TrimSoon();
        ClosePagesSoon(content);
        if (content is CollectionDetailsPage albumPage && forward && LibraryHubController.HasPendingAlbumArtAnimation())
        {
            content.Opacity = 1;
            content.RenderTransform = null;
            albumPage.PlayContentSlideIn(48d);
            return;
        }
        if (backConnectedAlbum is not null && content is HubAlbumsPage or HubArtistDetailsPage or CollectionDetailsPage)
        {
            content.RenderTransform = null;
            content.Opacity = 0;
            var fadeStoryboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            fadeStoryboard.Children.Add(Animate(content, "Opacity", 0, 1));
            fadeStoryboard.Play();

            void StartBackConnected()
            {
                var started = content switch
                {
                    HubAlbumsPage albums => albums.TryStartBackAlbumArt(backConnectedAlbum),
                    HubArtistDetailsPage artist => artist.TryStartBackAlbumArt(backConnectedAlbum),
                    CollectionDetailsPage album => album.TryStartBackAlbumArt(backConnectedAlbum),
                    _ => false,
                };
                if (!started) LibraryHubController.CancelBackAlbumArt();
            }

            if (content.IsLoaded)
            {
                DispatcherQueue.TryEnqueue(StartBackConnected);
            }
            else
            {
                void OnTargetLoaded(object sender, RoutedEventArgs e)
                {
                    content.Loaded -= OnTargetLoaded;
                    StartBackConnected();
                }
                content.Loaded += OnTargetLoaded;
            }
            return;
        }
        var offset = forward ? 48d : -48d;
        content.Opacity = 0;
        var transform = new Microsoft.UI.Xaml.Media.TranslateTransform { X = offset };
        content.RenderTransform = transform;

        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(Animate(content, "Opacity", 0, 1));
        storyboard.Children.Add(Animate(transform, "X", offset, 0));
        storyboard.Play();
    }

    private static Microsoft.UI.Xaml.Media.Animation.DoubleAnimation Animate(DependencyObject target, string property, double from, double to)
    {
        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(260)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, target);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    // Fades the artist colour in behind the navigation view at the window glaze opacity.
    private void SetArtistTint(Windows.UI.Color color, bool isTinted)
    {
        ArtistTintLayer.Fill = new SolidColorBrush(color);
        pageHasTint = isTinted;
        FadeArtistTint();
        AccentColourService.UpdateFromPage(color);
    }

    // An extension's page (a device's details) takes colours from its artwork like an album page: the window is tinted and
    // the adaptive theme follows the artwork. The page colour for the current theme is returned for the page to paint.
    private async System.Threading.Tasks.Task<JsonElement?> ApplyArtworkPageColourAsync(JsonElement? payload)
    {
        var path = payload is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("path", out var p) ? p.GetString() : null;
        if (HubFrame.Content is not FrameworkElement page || !System.IO.File.Exists(path)) return null;

        var sampled = await ArtistArtColor.VibrantAccentAsync(new Uri(path));
        // The page may have been left while the artwork was sampled.
        if (sampled is not { } source || !ReferenceEquals(page, HubFrame.Content)) return null;

        // Adaptive theme shows the artwork's own colour, as album pages do.
        var pageColour = hubSettings.AdaptiveAppTheme
            ? source
            : ArtistArtColor.ForTheme(source, page.ActualTheme == ElementTheme.Light).Background;
        SetArtistTint(pageColour, isTinted: true);
        OnAdaptiveAppThemeRequested(ArtistArtColor.IsLight(source) ? ElementTheme.Light : ElementTheme.Dark);
        return JsonSerializer.SerializeToElement($"#{pageColour.R:X2}{pageColour.G:X2}{pageColour.B:X2}", AppJsonContext.Default.String);
    }

    // Fades the tint back out so the window returns to its normal material.
    private void ClearArtistTint()
    {
        pageHasTint = false;
        FadeArtistTint();
        AccentColourService.UpdateFromPage(null);
    }

    // Whether the page shown gives the window its colour.
    private bool pageHasTint;

    private void FadeArtistTint()
    {
        var strength = pageHasTint ? hubSettings.WindowGlazeOpacity / 100.0 : 0;
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(Animate(ArtistTintLayer, "Opacity", ArtistTintLayer.Opacity, Look.Current.WindowTint ? strength : 0));
        storyboard.Play();
        sidebar.SetTint((ArtistTintLayer.Fill as SolidColorBrush)?.Color, Look.Current.SidebarTint ? strength : 0);
    }

    // Re-applies the tint when the user changes it while a page is open.
    private void OnGlazeSettingsChanged()
    {
        if (pageHasTint) FadeArtistTint();
    }

    private int folderDragSessionId;
    private bool isCheckingFolderDrag;
    private bool isDraggingFolder;
    private bool isAddingDroppedFolders;

    private async void OnRootDragEnter(object sender, DragEventArgs e)
    {
        if (isAddingDroppedFolders || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var session = ++folderDragSessionId;
        isCheckingFolderDrag = true;
        isDraggingFolder = false;
        e.AcceptedOperation = DataPackageOperation.Copy;

        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            if (session != folderDragSessionId || isAddingDroppedFolders) return;
            isDraggingFolder = items.OfType<StorageFolder>().Any();
            if (isDraggingFolder)
            {
                ShowFolderDropPrompt();
                e.Handled = true;
            }
        }
        catch
        {
            if (session == folderDragSessionId) isDraggingFolder = false;
        }
        finally
        {
            if (session == folderDragSessionId) isCheckingFolderDrag = false;
            deferral.Complete();
        }
    }

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        if (isAddingDroppedFolders || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        if (!isDraggingFolder && !isCheckingFolderDrag) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.IsCaptionVisible = false;
        e.DragUIOverride.IsGlyphVisible = false;
        e.Handled = true;
    }

    private void OnRootDragLeave(object sender, DragEventArgs e)
    {
        folderDragSessionId++;
        isCheckingFolderDrag = false;
        isDraggingFolder = false;
        if (!isAddingDroppedFolders) HideFolderDropOverlay();
    }

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        folderDragSessionId++;
        isCheckingFolderDrag = false;
        if (isAddingDroppedFolders || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        if (!isDraggingFolder) return;
        isDraggingFolder = false;
        e.Handled = true;

        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var folders = items.OfType<StorageFolder>()
                .Select(folder => folder.Path)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToList();
            if (folders.Count == 0)
            {
                HideFolderDropOverlay();
                return;
            }

            // A folder with the files of a DVD is a film to play, not a place with songs.
            var discs = await DroppedFiles.FilmsInAsync(folders);
            if (discs.Length > 0)
            {
                HideFolderDropOverlay();
                await viewModel.OpenAsync(discs);
                return;
            }

            isAddingDroppedFolders = true;
            ShowFolderDropProgress(folders.Count == 1 ? System.IO.Path.GetFileName(folders[0]) : null);
            await viewModel.AddLibraryFoldersAsync(folders);
        }
        catch (Exception ex)
        {
            // The items can go away under the drop (a disconnected drive, a zip's contents).
            viewModel.Error = ex.Message;
        }
        finally
        {
            isAddingDroppedFolders = false;
            HideFolderDropOverlay();
            deferral.Complete();
        }
    }

    private int folderOverlayAnimationId;
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? folderOverlayStoryboard;

    private void ShowFolderDropPrompt()
    {
        FolderDropView.Title = Strings.Get("ContentHub_DropFolderTitle.Text");
        FolderDropView.Message = Strings.Get("ContentHub_DropFolderSubtitle.Text");
        FolderDropProgressBar.Visibility = Visibility.Collapsed;
        FolderDropOverlay.IsHitTestVisible = false;
        AnimateFolderOverlayIn();
    }

    private void ShowFolderDropProgress(string? folderName)
    {
        FolderDropView.Title = Strings.Get("ContentHub_AddingFolderTitle.Text");
        FolderDropView.Message = string.IsNullOrWhiteSpace(folderName)
            ? Strings.Get("ContentHub_AddingFolderSubtitle.Text")
            : folderName;
        FolderDropProgressBar.Visibility = Visibility.Visible;
        FolderDropOverlay.IsHitTestVisible = true;
        if (FolderDropOverlay.Visibility != Visibility.Visible)
            AnimateFolderOverlayIn();
    }

    private void AnimateFolderOverlayIn()
    {
        folderOverlayAnimationId++;
        folderOverlayStoryboard?.Stop();
        FolderDropOverlay.Visibility = Visibility.Visible;

        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(220);
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(AnimateWithEase(FolderDropOverlay, "Opacity", FolderDropOverlay.Opacity, 1, TimeSpan.FromMilliseconds(180), ease));
        storyboard.Children.Add(AnimateWithEase(FolderDropViewTransform, "ScaleX", 0.92, 1, duration, ease));
        storyboard.Children.Add(AnimateWithEase(FolderDropViewTransform, "ScaleY", 0.92, 1, duration, ease));
        storyboard.Children.Add(AnimateWithEase(FolderDropViewTransform, "TranslateY", 24, 0, duration, ease));
        folderOverlayStoryboard = storyboard;
        storyboard.Play();
    }

    private void HideFolderDropOverlay()
    {
        FolderDropOverlay.IsHitTestVisible = false;
        if (FolderDropOverlay.Visibility != Visibility.Visible)
        {
            FolderDropProgressBar.Visibility = Visibility.Collapsed;
            return;
        }

        var animationId = ++folderOverlayAnimationId;
        folderOverlayStoryboard?.Stop();
        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        var storyboard = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        storyboard.Children.Add(AnimateWithEase(FolderDropOverlay, "Opacity", FolderDropOverlay.Opacity, 0, TimeSpan.FromMilliseconds(150), ease));
        storyboard.Completed += (_, _) =>
        {
            if (animationId != folderOverlayAnimationId) return;
            FolderDropProgressBar.Visibility = Visibility.Collapsed;
            FolderDropOverlay.Visibility = Visibility.Collapsed;
        };
        folderOverlayStoryboard = storyboard;
        storyboard.Play();
    }

    private static Microsoft.UI.Xaml.Media.Animation.DoubleAnimation AnimateWithEase(
        DependencyObject target,
        string property,
        double from,
        double to,
        TimeSpan duration,
        Microsoft.UI.Xaml.Media.Animation.EasingFunctionBase ease)
    {
        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = from,
            To = to,
            Duration = new Duration(duration),
            EasingFunction = ease
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, target);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, property);
        return animation;
    }
}
