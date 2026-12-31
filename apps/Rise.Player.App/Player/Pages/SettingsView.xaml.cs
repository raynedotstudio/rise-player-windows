using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

public sealed partial class SettingsView : UserControl, IHubPage
{
    private readonly Action<ElementTheme> onThemeChanged;
    private readonly IPlayerSettings preferences = PlayerSettingsStore.Instance;
    private readonly SettingsViewModel settings;
    private readonly ExtensionCatalogViewModel catalog;
    // Each page is made when it is first needed. Making them all together held the app up whenever settings opened.
    private SettingsGeneralPage? generalPage;
    private SettingsStreamingPage? streamingPage;
    private SettingsOnlinePage? onlinePage;
    private SettingsPlayerPage? playerPage;
    private SettingsOnScreenPage? onScreenPage;
    private SettingsSoundPage? soundPage;
    private SettingsVideoPage? videoPage;
    private SettingsAppearancePage? appearancePage;
    private SettingsLibraryPage? libraryPage;
    private SettingsComponentsPage? componentsPage;
    private SettingsAboutPage? aboutPage;
    // The settings that open in dialogs. They are kept, as the pages are.
    private readonly Dictionary<SettingsGroup, UserControl> groups = [];
    private readonly StackPanel shownParts = new() { Spacing = 2 };
    private bool isReady;

    public PlayerViewModel ViewModel { get; }

    internal Frame ContentFrame => SettingsFrame;

    public SettingsView(PlayerViewModel viewModel, Action<ElementTheme> onThemeChanged, bool compactSidebar = false, bool showTitle = true)
    {
        ViewModel = viewModel;
        this.onThemeChanged = onThemeChanged;
        InitializeComponent();

        if (compactSidebar)
        {
            // The sidebar has a heading of its own above this.
            RootGrid.Margin = new Thickness(0);
            SettingsScroll.Margin = new Thickness(0, 8, 0, 0);
            SettingsFrame.Margin = new Thickness(0, -8, 0, 56);
        }

        settings = new SettingsViewModel(viewModel, preferences);
        catalog = new ExtensionCatalogViewModel(viewModel);
        // It takes its theme from where it is shown: over a video the sidebar is dark whatever the theme of the app.
        settings.ThemeChanged += onThemeChanged;
        SettingsTokenView.ItemsSource = segments;
        SettingsScroll.ViewChanged += (_, _) => ShowMoreWhenNear();
        SettingsScroll.SizeChanged += (_, _) => ShowMoreWhenNear();
        shownParts.SizeChanged += (_, _) => ShowMoreWhenNear();

        // These settings are kept, and shown again when they are gone back to.
        var wasShown = false;
        Loaded += (_, _) =>
        {
            ViewModel.ExtensionsReloaded -= OnExtensionsReloaded;
            ViewModel.ExtensionsReloaded += OnExtensionsReloaded;
            if (wasShown) OnExtensionsReloaded();
            wasShown = true;
        };
        Unloaded += (_, _) => { if (!IsLoaded) ViewModel.ExtensionsReloaded -= OnExtensionsReloaded; };

        isReady = true;
        SettingsTokenView.SelectedItem = segments[0];
        ShowPage(segments[0].Page);
    }

    void IHubPage.Close() => libraryPage?.Close();

    private SettingsGeneralPage GeneralPage => generalPage ??= Ready(
        new SettingsGeneralPage { ViewModel = ViewModel, Preferences = preferences }, (page, busy) => page.SetInitializing(busy), page => page.SyncFromState());

    private SettingsStreamingPage StreamingPage => streamingPage ??= Ready(
        new SettingsStreamingPage(), (_, _) => { }, page => page.SyncFromState());

    private SettingsOnlinePage OnlinePage => onlinePage ??= Ready(
        new SettingsOnlinePage { Settings = settings, Preferences = preferences }, (page, busy) => page.SetInitializing(busy), page => page.SyncFromState());

    private SettingsOnScreenPage OnScreenPage => onScreenPage ??= new SettingsOnScreenPage();

    private SettingsPlayerPage PlayerSettings => playerPage ??= new SettingsPlayerPage { ViewModel = ViewModel, Settings = settings };

    private SettingsVideoPage VideoPage => videoPage ??= Ready(
        new SettingsVideoPage { Settings = settings, Preferences = preferences }, (_, _) => { }, page => page.SyncFromState());

    private SettingsSoundPage SoundPage => soundPage ??= Ready(
        new SettingsSoundPage { ViewModel = ViewModel, Settings = settings, Preferences = preferences }, (page, busy) => page.SetInitializing(busy),
        page =>
        {
            page.SyncFromState();
            page.ApplyComponentStates(IsEqualiserReady);
        });

    private SettingsLibraryPage LibraryPage => libraryPage ??= Ready(
        new SettingsLibraryPage { ViewModel = ViewModel, Settings = settings, Preferences = preferences }, (page, busy) => page.SetInitializing(busy), page => page.SyncFromState());

    private SettingsAppearancePage AppearancePage
    {
        get
        {
            if (appearancePage is not null) return appearancePage;
            appearancePage = Ready(
                new SettingsAppearancePage { ViewModel = ViewModel, Preferences = preferences }, (page, busy) => page.SetInitializing(busy), page => page.SyncFromState());
            appearancePage.ThemeChanged += onThemeChanged;
            return appearancePage;
        }
    }

    private UserControl PartOf(SettingsGroup group)
    {
        if (groups.TryGetValue(group, out var part)) return part;
        part = group switch
        {
            SettingsGroup.Notifications => new SettingsNotificationsGroup { Preferences = preferences },
            SettingsGroup.Colours => new SettingsColoursGroup(),
            SettingsGroup.LibraryLook => new SettingsLibraryLookGroup(),
            SettingsGroup.NowPlaying => new SettingsNowPlayingGroup { ViewModel = ViewModel, Preferences = preferences },
            SettingsGroup.Visualiser => new SettingsVisualiserGroup { ViewModel = ViewModel, Settings = settings },
            SettingsGroup.PopOut => new SettingsPopOutGroup(),
            SettingsGroup.Lyrics => new SettingsLyricsGroup(),
            SettingsGroup.Behaviour => new SettingsBehaviourGroup { ViewModel = ViewModel },
            SettingsGroup.OnlineInfo => new SettingsOnlineInfoGroup { Preferences = preferences },
            SettingsGroup.Storage => new SettingsStorageGroup { ViewModel = ViewModel, Preferences = preferences },
            _ => throw new ArgumentOutOfRangeException(nameof(group), group, null),
        };
        (part as ISettingsPart)?.SyncFromState();
        return groups[group] = part;
    }

    /// <summary>Opens a group of settings over the page.</summary>
    /// <param name="target">A setting in it to go to.</param>
    internal void OpenGroup(SettingsGroup group, FrameworkElement? target = null) => _ = ErrorDialog.Guard(XamlRoot, async () =>
    {
        Task Reset() => ResetAsync(SettingsArea.Of(group));
        ContentDialog dialog;
        switch (group)
        {
            case SettingsGroup.Controls: dialog = new CustomiseControlsDialog(ViewModel, Reset); break;
            case SettingsGroup.Sidebar: dialog = new CustomiseSidebarDialog(Reset); break;
            case SettingsGroup.Subtitles: dialog = new SubtitlesDialog(settings, Reset); break;
            case SettingsGroup.Shortcuts: dialog = new ShortcutsDialog(Reset); break;
            default:
                var place = SettingsGroupPlace.All.First(place => place.Group == group);
                var part = PartOf(group);
                // Some of them can also be changed from the player's menus.
                (part as ISettingsPart)?.SyncFromState();
                dialog = new SettingsGroupDialog(place.Title, place.Hint, part, Reset, target);
                break;
        }
        dialog.XamlRoot = XamlRoot;
        await dialog.ShowInAppThemeAsync();
    });

    /// <summary>
    /// Opens the settings of the visualiser, of now playing, of the playback controls or of the sidebar on their own,
    /// without a settings page behind them.
    /// </summary>
    internal static Task OpenAloneAsync(SettingsGroup group, XamlRoot root, PlayerViewModel player) => ErrorDialog.Guard(root, async () =>
    {
        var store = PlayerSettingsStore.Instance;
        var settings = new SettingsViewModel(player, store);
        UserControl? part = group switch
        {
            SettingsGroup.Visualiser => new SettingsVisualiserGroup { ViewModel = player, Settings = settings },
            SettingsGroup.NowPlaying => new SettingsNowPlayingGroup { ViewModel = player, Preferences = store },
            SettingsGroup.Controls or SettingsGroup.Sidebar => null,
            _ => throw new ArgumentOutOfRangeException(nameof(group), group, null),
        };
        void Sync() => (part as ISettingsPart)?.SyncFromState();
        async Task Reset()
        {
            await settings.ResetAsync(SettingsArea.Of(group));
            Sync();
        }
        Sync();
        ContentDialog dialog;
        if (group == SettingsGroup.Sidebar) dialog = new CustomiseSidebarDialog(Reset);
        else if (part is null) dialog = new CustomiseControlsDialog(player, Reset);
        else
        {
            var place = SettingsGroupPlace.All.First(place => place.Group == group);
            dialog = new SettingsGroupDialog(place.Title, place.Hint, part, Reset);
        }
        dialog.XamlRoot = root;
        await dialog.ShowInAppThemeAsync();
    });

    private SettingsComponentsPage ComponentsPage => componentsPage ??= new SettingsComponentsPage { ViewModel = new ExtensionsSettingsViewModel(catalog), PlayerViewModel = ViewModel };

    private SettingsAboutPage AboutPage => aboutPage ??= new SettingsAboutPage();

    private bool IsEqualiserReady => PlayerSettingsStore.Instance.IsComponentEnabled("Equaliser") && ViewModel.IsEqualiserInstalled;

    // Fills a new page from what is saved, without taking that for the user changing settings.
    private static T Ready<T>(T page, Action<T, bool> setInitializing, Action<T> sync)
    {
        setInitializing(page, true);
        try
        {
            sync(page);
        }
        finally
        {
            setInitializing(page, false);
        }
        return page;
    }

    private void SyncAllFromState()
    {
        generalPage?.SyncFromState();
        streamingPage?.SyncFromState();
        onlinePage?.SyncFromState();
        soundPage?.SyncFromState();
        videoPage?.SyncFromState();
        appearancePage?.SyncFromState();
        libraryPage?.SyncFromState();
        foreach (var part in groups.Values.OfType<ISettingsPart>()) part.SyncFromState();
    }

    private void OnExtensionsReloaded()
    {
        soundPage?.ApplyComponentStates(IsEqualiserReady);
        foreach (var part in groups.Values.OfType<ISettingsPart>()) part.SyncFromState();
        libraryPage?.SyncFromState();
        componentsPage?.Refresh();
    }

    private void OnSettingsTokenViewSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (SettingsTokenView.SelectedItem is not SettingsSegment segment) return;
        ShowPage(segment.Page);
        ShowSelectedTab();
    }

    // The tabs scroll where there is no room for them all, and a setting found by search can be on any of them.
    private void ShowSelectedTab() =>
        (SettingsTokenView.ContainerFromItem(SettingsTokenView.SelectedItem) as UIElement)?.StartBringIntoView(
            // In the middle, clear of the arrows at the ends.
            new BringIntoViewOptions { AnimationDesired = true, HorizontalAlignmentRatio = 0.5 });

    // Opens the Library segment with the CD ripping options expander expanded.
    public void ShowCdRippingOptions() => OpenAt(SettingsPage.Library, () => LibraryPage.ExpandCdRipping());

    public void ShowLyricsSettings() => OpenAt(SettingsPage.Personalise, () => OpenGroup(SettingsGroup.Lyrics));

    // The tabs go back to the first one when their template is applied, so on settings that have only just been made that
    // has to happen before a tab is chosen, and it can only happen once they are on the page.
    private void OpenAt(SettingsPage page, Action then)
    {
        if (IsLoaded)
        {
            SettingsTokenView.ApplyTemplate();
            SelectSegment(page);
            ShowPage(page);
            then();
            return;
        }

        void OnLoaded(object sender, RoutedEventArgs args)
        {
            Loaded -= OnLoaded;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (IsLoaded) OpenAt(page, then);
            });
        }
        Loaded += OnLoaded;
    }

    private void SelectSegment(SettingsPage page)
    {
        var segment = segments.First(s => s.Page == page);
        if (!ReferenceEquals(SettingsTokenView.SelectedItem, segment))
            SettingsTokenView.SelectedItem = segment;
    }

    private void ShowPage(SettingsPage page)
    {
        // SelectionChanged can fire during InitializeComponent, before there is anything to show.
        if (!isReady || shownPage == page) return;
        shownPage = page;

        shownParts.Children.Clear();
        partsToShow = PartsOf(page).GetEnumerator();
        // All settings opens with its first page, and the others follow as they are scrolled to.
        if (page == SettingsPage.All)
        {
            for (var i = 0; i < 2; i++) ShowNextPart();
            ShowMoreWhenNear();
        }
        else while (ShowNextPart()) { }
        SettingsFrame.Content = shownParts;
        SettingsScroll.ChangeView(null, 0, null, disableAnimation: true);
        SlidePageUp(shownParts);
    }

    private SettingsPage? shownPage;

    // What a tab holds, from the top down.
    private IEnumerable<FrameworkElement> PartsOf(SettingsPage page) => page switch
    {
        SettingsPage.All => AllParts(),
        SettingsPage.General => [GeneralPage, ResetPart(page)],
        SettingsPage.Playback => [PlayerSettings, SoundPage, VideoPage, OnlinePage, ResetPart(page)],
        SettingsPage.Library => [LibraryPage, StreamingPage, ResetPart(page)],
        SettingsPage.Personalise => [AppearancePage, OnScreenPage, ResetPart(page)],
        SettingsPage.Components => [ComponentsPage],
        _ => [AboutPage, ResetPart(page)],
    };

    // Every page under its name, with one place at the end to put them all back.
    private IEnumerable<FrameworkElement> AllParts()
    {
        foreach (var segment in segments.Where(segment => segment.Page != SettingsPage.All))
        {
            var name = new TextBlock
            {
                Text = segment.Label,
                Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
                Margin = new Thickness(0, segment.Page == SettingsPage.General ? 20 : 56, 0, -6),
            };
            AutomationProperties.SetHeadingLevel(name, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
            yield return name;
            foreach (var part in PartsOf(segment.Page).Where(part => part is not SettingsResetPart)) yield return part;
        }
        yield return ResetPart(SettingsPage.All);
    }

    // The parts of the shown page that are not on it yet.
    private IEnumerator<FrameworkElement>? partsToShow;

    private bool ShowNextPart()
    {
        if (partsToShow?.MoveNext() != true) return false;
        var part = partsToShow.Current;
        shownParts.Children.Add(part);
        // Its list is read afresh each time it is shown.
        if (part is SettingsComponentsPage list) list.Refresh();
        return true;
    }

    // How close to the end of what is there, in heights of the view, the next part of All settings is added.
    private const double NearEnd = 0.75;
    private bool isAddingSoon;

    // Some pages take much memory, for the fonts or the sound devices they list, and may never be scrolled to. They are
    // added one at a time, so the app can draw and answer in between.
    private void ShowMoreWhenNear()
    {
        if (isAddingSoon || shownPage != SettingsPage.All) return;
        isAddingSoon = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            isAddingSoon = false;
            // Another page may have been chosen meanwhile. With no height yet, its size changing brings this back.
            if (shownPage != SettingsPage.All || SettingsScroll.ViewportHeight <= 0) return;
            if (SettingsScroll.ScrollableHeight - SettingsScroll.VerticalOffset > SettingsScroll.ViewportHeight * NearEnd) return;
            if (ShowNextPart()) ShowMoreWhenNear();
        });
    }

    private readonly Dictionary<SettingsPage, SettingsResetPart> resetParts = [];

    private SettingsResetPart ResetPart(SettingsPage page) => resetParts.TryGetValue(page, out var part) ? part
        : resetParts[page] = new SettingsResetPart(page, segments.First(segment => segment.Page == page).Label, ResetAsync);

    // Fades the page in while sliding it up from slightly below its final position.
    private static void SlidePageUp(UIElement page)
    {
        const double offset = 24;
        var transform = new TranslateTransform { Y = offset };
        page.RenderTransform = transform;
        page.Opacity = 0;

        var duration = new Duration(TimeSpan.FromMilliseconds(250));
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

        var slide = new DoubleAnimation { From = offset, To = 0, Duration = duration, EasingFunction = easing };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, nameof(TranslateTransform.Y));

        var fade = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = easing };
        Storyboard.SetTarget(fade, page);
        Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));

        var storyboard = new Storyboard();
        storyboard.Children.Add(slide);
        storyboard.Children.Add(fade);
        storyboard.Play();
    }

    private readonly SettingsSegment[] segments =
    {
        new(SettingsPage.All, "\uE71D", "Settings_Segment_All.Content"),
        new(SettingsPage.General, "\uE713", "Settings_Segment_General.Content"),
        new(SettingsPage.Playback, "\uE768", "Settings_Segment_Playback.Content"),
        new(SettingsPage.Library, "\uEA69", "Settings_Segment_Library.Content"),
        new(SettingsPage.Personalise, "\uE771", "Settings_Segment_Personalise.Content"),
        new(SettingsPage.Components, "\uEA86", "Settings_Segment_Components.Content"),
        new(SettingsPage.About, "\uE946", "Settings_AboutCommand.Label"),
    };

    private SettingsSearchIndex? searchIndex;

    // Made afresh each time the search is started, since which settings apply changes with extensions and devices.
    private void OnSettingsSearchGotFocus(object sender, RoutedEventArgs args)
    {
        searchHasFocus = true;
        searchIndex = BuildSearchIndex();
    }

    private const double SearchBoxWidth = 260;
    private double tokensWidth = double.PositiveInfinity;
    private bool searchIsButton;
    private bool searchIsOpen;
    private bool searchHasFocus;

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs args)
    {
        // The last tab only exists once there has been room to show it; until then the tabs need more than there is.
        if (SettingsTokenView.Visibility == Visibility.Visible && SettingsTokenView.ItemsPanelRoot is { } panel
            && SettingsTokenView.ContainerFromIndex(segments.Length - 1) is FrameworkElement { ActualWidth: > 0 } last)
            tokensWidth = last.TransformToVisual(panel).TransformPoint(default).X + last.ActualWidth;

        searchIsButton = TabRow.ActualWidth < tokensWidth + TabRow.ColumnSpacing + SearchBoxWidth;
        if (!searchIsButton) searchIsOpen = false;
        ShowSearch();
    }

    // With no room beside the tabs the search is a button, so the tabs are never cut short for it. Pressed, the box takes
    // the tabs' place until it is done with.
    private void ShowSearch()
    {
        var isOverTabs = searchIsButton && searchIsOpen;
        SettingsSearchButton.Visibility = (searchIsButton && !searchIsOpen).ToVisibility();
        SettingsSearchBox.Visibility = (!searchIsButton || searchIsOpen).ToVisibility();
        SettingsTokenView.Visibility = (!isOverTabs).ToVisibility();
        Grid.SetColumn(SettingsSearchBox, isOverTabs ? 0 : 1);
        Grid.SetColumnSpan(SettingsSearchBox, isOverTabs ? 2 : 1);
        SettingsSearchBox.Width = isOverTabs ? double.NaN : SearchBoxWidth;
    }

    private void OnSettingsSearchButtonClick(object sender, RoutedEventArgs args)
    {
        searchIsOpen = true;
        ShowSearch();
        SettingsSearchBox.UpdateLayout();
        SettingsSearchBox.Focus(FocusState.Programmatic);
    }

    private void CloseSearch()
    {
        if (!searchIsOpen) return;
        searchIsOpen = false;
        SettingsSearchBox.Text = "";
        SettingsSearchBox.ItemsSource = null;
        ShowSearch();
    }

    private void OnSettingsSearchLostFocus(object sender, RoutedEventArgs args)
    {
        searchHasFocus = false;
        // Focus also leaves for a moment on its way between the box, its buttons and the list under it.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!searchHasFocus && !SettingsSearchBox.IsSuggestionListOpen) CloseSearch();
        });
    }

    private void OnSettingsSearchKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key != Windows.System.VirtualKey.Escape || !searchIsOpen) return;
        args.Handled = true;
        CloseSearch();
        SettingsSearchButton.Focus(FocusState.Keyboard);
    }

    private SettingsSearchIndex BuildSearchIndex()
    {
        var index = new SettingsSearchIndex();
        foreach (var segment in segments.Where(segment => segment.Page != SettingsPage.All))
        {
            foreach (var part in PartsOf(segment.Page).OfType<UserControl>()) index.AddPage(segment.Page, segment.Label, segment.Glyph, part);
            foreach (var place in SettingsGroupPlace.All.Where(place => place.Page == segment.Page))
                index.AddPage(segment.Page, $"{segment.Label} › {place.Title}", place.Glyph, PartOf(place.Group), place.Group);
        }
        return index;
    }

    private void OnSettingsSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        if (string.IsNullOrWhiteSpace(sender.Text))
        {
            sender.ItemsSource = null;
            return;
        }
        var found = (searchIndex ??= BuildSearchIndex()).Find(sender.Text);
        sender.ItemsSource = found.Count > 0 ? found
            : new[] { new SettingsSearchResult(Strings.Get("Settings_SearchNothing.Text"), "", SettingsPage.General, null, Array.Empty<SettingsExpander>(), "\uE721", (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"]) };
    }

    // Enter without choosing takes the best match.
    private void OnSettingsSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var chosen = args.ChosenSuggestion as SettingsSearchResult
            ?? (searchIndex ??= BuildSearchIndex()).Find(args.QueryText ?? "").FirstOrDefault();
        if (chosen?.Element is null) return;
        sender.Text = "";
        sender.ItemsSource = null;
        CloseSearch();
        GoToSetting(chosen);
    }

    // Opens the setting's page and whatever it is folded inside, then scrolls to it and picks it out for a moment.
    private void GoToSetting(SettingsSearchResult setting)
    {
        SelectSegment(setting.Page);
        ShowPage(setting.Page);
        if (setting.Group is { } group)
        {
            OpenGroup(group, setting.Element);
            return;
        }
        foreach (var expander in setting.Expanders) expander.IsExpanded = true;
        if (setting.Element is SettingsExpander own) own.IsExpanded = true;

        BringIntoView(setting.Element!, ratio: 0.3, () => PickOut(setting.Element!));
    }

    // Scrolls once the page has been laid out and has slid into place, or it would scroll to where the setting was.
    private void BringIntoView(FrameworkElement element, double ratio, Action? then = null)
    {
        var settled = DispatcherQueue.CreateTimer();
        searchTimer = settled;
        settled.Interval = TimeSpan.FromMilliseconds(320);
        settled.IsRepeating = false;
        settled.Tick += (_, _) =>
        {
            if (!ReferenceEquals(searchTimer, settled)) return;
            // The tabs may not have been made yet when this one was chosen.
            ShowSelectedTab();
            element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = ratio });
            then?.Invoke();
        };
        settled.Start();
    }

    // Kept so the timer is not collected before it ticks, and so a newer search replaces an older one.
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? searchTimer;

    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? pickOutTimer;

    // Outlines a setting for a moment.
    internal static void PickOut(FrameworkElement setting)
    {
        if (setting is not Control card) return;
        card.BorderBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        card.BorderThickness = new Thickness(2);
        var done = card.DispatcherQueue.CreateTimer();
        pickOutTimer = done;
        done.Interval = TimeSpan.FromSeconds(1.8);
        done.IsRepeating = false;
        done.Tick += (_, _) =>
        {
            card.ClearValue(Control.BorderBrushProperty);
            card.ClearValue(Control.BorderThicknessProperty);
        };
        done.Start();
    }

    internal async Task ResetAsync(SettingsArea area)
    {
        await settings.ResetAsync(area);
        if (area.HasLyrics) await ((SettingsLyricsGroup)PartOf(SettingsGroup.Lyrics)).ResetLyricsFromDefaultsAsync();
        SyncAllFromState();
    }
}
