using Rise.Library.Native;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Controls;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Windows.UI;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

/// <summary>
/// The panel that slides in over the right of the content hub and of now playing with the queue, lyrics, settings or
/// video settings. Pinned, it takes a column of its own and the content moves aside for it. The queue and lyrics are
/// open or closed for the whole app: moving between the two pages with one of them open shows it there.
/// Unless it is pinned, a click anywhere else but the playback controls closes it.
/// </summary>
public sealed partial class MediaSidebar : UserControl
{
    private const double DefaultWidth = 360;
    private const double EdgeGap = 8;
    private const double WidestWidth = 560;
    // The title bar lies over the top of both pages.
    private const double TitleBarHeight = 48;

    private readonly PlayerViewModel viewModel;
    private readonly PlayerMenus menus;
    private readonly Action<ElementTheme> onThemeChanged;
    private readonly ColumnDefinition column;
    private readonly Func<double, IEnumerable<SettleAnimation.Track>> contentMoves;
    private readonly SettleAnimation motion = new();
    private readonly Dictionary<HubPlayerAction, FrameworkElement> pages = new();
    private QueueView? queueView;
    private SettingsView? settingsView;
    // Settings and video settings, which only this sidebar knows are open.
    private HubPlayerAction? ownPage;
    private HubPlayerAction? shownPage;
    // Lyrics have nothing above them, unlike the other pages.
    private readonly ScrollEdge pageEdge;
    private readonly ScrollEdge lyricsEdge;
    private bool isActive;
    private double pageWidth;
    private double barHeight;
    private double besideBar;
    private double pinnedBackdropWidth;
    private (Color? Colour, double Opacity) tint;
    private Storyboard? tintFade;
    // The window's content while this is on it, and the click outside the panel that has yet to be let go.
    private UIElement? clickRoot;
    private (uint Pointer, HubPlayerAction Page)? outsideClick;
    private readonly PointerEventHandler onRootPressed;
    private readonly PointerEventHandler onRootReleased;

    /// <param name="column">The column at the right of the page that a pinned sidebar takes its room from.</param>
    /// <param name="contentMoves">Told how much width the content has just lost, and answers with what should move.</param>
    internal MediaSidebar(
        PlayerViewModel viewModel,
        PlayerMenus menus,
        Action<ElementTheme> onThemeChanged,
        ColumnDefinition column,
        Func<double, IEnumerable<SettleAnimation.Track>> contentMoves)
    {
        this.viewModel = viewModel;
        this.menus = menus;
        this.onThemeChanged = onThemeChanged;
        this.column = column;
        this.contentMoves = contentMoves;
        InitializeComponent();
        pageEdge = new ScrollEdge(ScrolledAway, ScrollEdgePlace.Panel);
        lyricsEdge = new ScrollEdge(ScrolledAway, ScrollEdgePlace.Open);
        SizeChanged += (_, _) => ArrangeInPlace();
        ShowShape(ShapeNow);
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        SidebarGrabber.ShowOnHover(Edge, this, RememberWidth);
        onRootPressed = OnRootPointerPressed;
        onRootReleased = OnRootPointerReleased;
        Loaded += (_, _) => WatchClicks(XamlRoot.Content);
        // Moving between hosts can report the unload after the load.
        Unloaded += (_, _) => { if (!IsLoaded) WatchClicks(null); };
    }

    // Buttons and lists mark their clicks as handled, so those are asked for too. Menus and dialogs are not part of the
    // window's content, so using one that the sidebar opened does not close it.
    private void WatchClicks(UIElement? root)
    {
        if (clickRoot == root) return;
        if (clickRoot is not null)
        {
            clickRoot.RemoveHandler(PointerPressedEvent, onRootPressed);
            clickRoot.RemoveHandler(PointerReleasedEvent, onRootReleased);
        }
        clickRoot = root;
        outsideClick = null;
        if (root is null) return;
        root.AddHandler(PointerPressedEvent, onRootPressed, handledEventsToo: true);
        root.AddHandler(PointerReleasedEvent, onRootReleased, handledEventsToo: true);
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        outsideClick = PlayerSettingsStore.Instance.IsOn(SettingKey.PlayerSidebarLightDismiss) && isActive && !viewModel.IsSidebarPinned && shownPage is { } page && !Contains(e.OriginalSource as DependencyObject) && !IsOnPlaybackControls(e)
            ? (e.Pointer.PointerId, page)
            : null;
    }

    // Closes once the click has done its work. If that closed the sidebar or changed its page, it is left alone.
    // Dragging a song to the queue never gets here, because a drag takes the pointer over.
    private void OnRootPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (outsideClick is not { } click || click.Pointer != e.Pointer.PointerId) return;
        outsideClick = null;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (isActive && !viewModel.IsSidebarPinned && shownPage == click.Page) Toggle(click.Page);
        });
    }

    private bool Contains(DependencyObject? element)
    {
        while (element is not null && element != this) element = VisualTreeHelper.GetParent(element);
        return element is not null;
    }

    // Goes by the place, because a click between two buttons falls through to what is behind them.
    private bool IsOnPlaybackControls(PointerRoutedEventArgs e)
    {
        if (PlaybackControls is not { Visibility: Visibility.Visible, IsHitTestVisible: true } controls) return false;
        var place = e.GetCurrentPoint(controls).Position;
        return place.X >= 0 && place.Y >= 0 && place.X <= controls.ActualWidth && place.Y <= controls.ActualHeight;
    }

    /// <summary>The page's playback controls, which can be used without closing the sidebar.</summary>
    internal FrameworkElement? PlaybackControls { get; init; }

    /// <summary>Raised when settings open or close here, so the media bar's button can show it.</summary>
    internal event Action<bool>? SettingsShownChanged;

    /// <summary>Now playing can show its settings with nothing playing. The hub has them on a page of their own.</summary>
    internal bool ShowsSettingsWithoutMedia { get; init; }

    /// <summary>Fades the background of the pinned panel to the tint the page gives the rest of the window.</summary>
    internal void SetTint(Color? colour, double opacity)
    {
        if (colour is null) opacity = 0;
        if (tint == (colour, opacity)) return;
        tint = (colour, opacity);

        if (WindowTint.Fill is not SolidColorBrush brush) WindowTint.Fill = brush = new SolidColorBrush(colour ?? Microsoft.UI.Colors.Transparent) { Opacity = PinnedBackdrop.Opacity };
        var fromOpacity = WindowTint.Opacity;
        var fromColour = fromOpacity > 0 ? brush.Color : colour ?? brush.Color;
        tintFade?.Stop();
        brush.Color = colour ?? fromColour;
        WindowTint.Opacity = opacity;

        var duration = new Duration(TimeSpan.FromMilliseconds(400));
        var colourFade = new ColorAnimation { From = fromColour, To = brush.Color, Duration = duration, EnableDependentAnimation = true, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(colourFade, brush);
        Storyboard.SetTargetProperty(colourFade, nameof(SolidColorBrush.Color));
        var opacityFade = new DoubleAnimation { From = fromOpacity, To = opacity, Duration = duration, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(opacityFade, WindowTint);
        Storyboard.SetTargetProperty(opacityFade, nameof(Opacity));
        tintFade = new Storyboard { Children = { colourFade, opacityFade } };
        tintFade.Play();
    }

    internal SettleAnimation Motion => motion;

    /// <summary>The width a pinned sidebar takes from the content once it has settled.</summary>
    internal double ReservedWidth { get; private set; }

    /// <summary>Raised when that has changed.</summary>
    internal event Action? ReservedWidthChanged;

    /// <summary>
    /// Raised with the width of the column at the right of the window that a pinned panel fills with its own background,
    /// or 0. The window's background has to end there.
    /// </summary>
    internal event Action<double>? PinnedBackdropChanged;

    /// <summary>
    /// Whether this sidebar's page is the one on screen. The hub and now playing each have a sidebar, but an extension
    /// gives the app a single lyrics view, so only one of them can hold it.
    /// </summary>
    internal void SetActive(bool active)
    {
        if (isActive == active) return;
        isActive = active;
        if (active)
        {
            Update();
            return;
        }
        ownPage = null;
        ShowPage(null, animate: false);
        if (pages.TryGetValue(HubPlayerAction.Lyrics, out var lyrics)) ((Grid)lyrics).Children.Clear();
    }

    /// <summary>Whether it has a page open.</summary>
    internal bool IsOpen => isActive && shownPage is not null;

    /// <summary>
    /// Keeps it closed while the window turns into the small player or back. What was open slides away, and comes back
    /// once this ends.
    /// </summary>
    internal bool IsHeld
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Update();
        }
    }

    internal void Toggle(HubPlayerAction page)
    {
        switch (page)
        {
            case HubPlayerAction.Queue:
                viewModel.ToggleQueueCommand.Execute(null);
                break;
            case HubPlayerAction.Lyrics:
                if (viewModel.IsMusic) viewModel.ToggleSidebarCommand.Execute(null);
                break;
            default:
                // Set first, so the page replaces the queue or lyrics instead of the sidebar closing between them.
                ownPage = ownPage == page ? null : page;
                if (ownPage is not null)
                {
                    if (viewModel.ShowQueue) viewModel.ToggleQueueCommand.Execute(null);
                    if (viewModel.ShowLyrics) viewModel.ToggleSidebarCommand.Execute(null);
                }
                Update();
                break;
        }
    }

    internal void ShowSettings()
    {
        if (ownPage != HubPlayerAction.Settings) Toggle(HubPlayerAction.Settings);
    }

    internal void ShowLyricsSettings()
    {
        ShowSettings();
        settingsView?.ShowLyricsSettings();
    }

    /// <summary>Fits the sidebar to its page. It ends above the playback controls where the two would meet.</summary>
    /// <param name="pageWidth">The whole width of the page, with the sidebar's column.</param>
    /// <param name="barHeight">How far the playback controls reach up from the bottom, or 0 without any.</param>
    /// <param name="besideBar">The free width to the right of the controls while the sidebar lies over the page.</param>
    internal void Place(double pageWidth, double barHeight, double besideBar)
    {
        if (pageWidth <= 0) return;
        this.pageWidth = pageWidth;
        this.barHeight = barHeight;
        this.besideBar = besideBar;
        ArrangeInPlace();
    }

    // For changes that do not make the sidebar slide. If it is sliding already, OnSettled follows when it is done.
    private void ArrangeInPlace()
    {
        Arrange();
        if (motion.Current(Slide, nameof(TranslateTransform.X), 0) == 0) OnSettled();
    }

    // What a pinned sidebar can have and still leave the content usable.
    private double PinnedRoom => ResponsiveLayout.ClampSidebarWidth(ResponsiveLayout.MaximumSidebarWidth, pageWidth);

    // On a narrow page there is no room for both, so there even a pinned sidebar lies over the content.
    private bool TakesColumn => viewModel.IsSidebarPinned && shownPage is not null && PinnedRoom >= MinWidth + EdgeGap;

    private double PanelWidth => Math.Clamp(Width, MinWidth, MaxWidth);

    private void Arrange()
    {
        // It keeps its place while it slides out.
        if (pageWidth <= 0 || shownPage is null) return;
        var room = TakesColumn ? PinnedRoom - EdgeGap : pageWidth - (EdgeGap * 2);
        MaxWidth = Math.Clamp(room, MinWidth, WidestWidth);
        isColumn = TakesColumn;
        // It is laid out only once for a change of its height, as large as it gets. Until that is over, some of it is cut off.
        var resting = RestingShape;
        Margin = isStretching ? new Thickness(EdgeGap) : new Thickness(EdgeGap, resting.Top, EdgeGap, resting.Bottom);
        TakeRoom();

        ShowShape(ShapeNow);
        // While it moves the window's background stays whole, or there would be nothing behind the gap.
        if (!isColumn) SetPinnedBackdropWidth(0);
        Moved?.Invoke();
    }

    private void SetPinnedBackdropWidth(double width)
    {
        if (Math.Abs(pinnedBackdropWidth - width) < 0.01) return;
        pinnedBackdropWidth = width;
        PinnedBackdropChanged?.Invoke(width);
    }

    private void OnSettled()
    {
        if (isColumn && !isStretching && shownPage is not null) SetPinnedBackdropWidth(ReservedWidth);
    }

    // Takes or gives back the column in a single layout, and returns the width the content lost by it.
    private double TakeRoom()
    {
        var wanted = TakesColumn ? PanelWidth + EdgeGap : 0;
        var lost = wanted - ReservedWidth;
        if (Math.Abs(lost) < 0.5) return 0;
        ReservedWidth = wanted;
        column.Width = new GridLength(wanted);
        ReservedWidthChanged?.Invoke();
        return lost;
    }

    private void OnPinnedChanged()
    {
        if (shownPage is null) return;
        var from = motion.Current(Slide, nameof(TranslateTransform.X), 0);
        var before = ReservedWidth;
        if (TakesColumn != isColumn) Reshape(SettleAnimation.Milliseconds, SettleAnimation.Power);
        Arrange();
        Settle(from, 0, ReservedWidth - before, animate: true, OnSettled);
    }

    // The sidebar slides, and the content glides to the place it has just been given.
    private void Settle(double from, double to, double lost, bool animate, Action? completed = null)
    {
        Slide.X = to;
        var tracks = new List<SettleAnimation.Track> { new(Slide, nameof(TranslateTransform.X), from, to) };
        if (Math.Abs(lost) >= 0.5) tracks.AddRange(contentMoves(lost));
        motion.Start(tracks, animate, completed);
        Moved?.Invoke();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.ShowQueue) or nameof(PlayerViewModel.ShowLyrics):
                if (viewModel.ShowQueue || viewModel.ShowLyrics) ownPage = null;
                Update();
                // Opened again where it already was, it is not loaded again.
                if (viewModel.ShowLyrics) LyricsPlace.Settle(viewModel.SidebarElement);
                break;
            case nameof(PlayerViewModel.HasMedia) or nameof(PlayerViewModel.IsMusic):
                if (!viewModel.HasMedia && !(ShowsSettingsWithoutMedia && ownPage == HubPlayerAction.Settings)) ownPage = null;
                Update();
                break;
            case nameof(PlayerViewModel.IsSidebarPinned):
                OnPinnedChanged();
                break;
            case nameof(PlayerViewModel.SidebarElement):
                if (isActive) MountLyrics();
                break;
            case nameof(PlayerViewModel.IsPlaying):
                RunWaveform();
                break;
        }
    }

    private void Update()
    {
        if (!isActive) return;
        var hasPages = viewModel.HasMedia || (ShowsSettingsWithoutMedia && ownPage == HubPlayerAction.Settings);
        HubPlayerAction? wanted = IsHeld || !hasPages ? null
            : ownPage is { } own ? own
            : viewModel.ShowQueue ? HubPlayerAction.Queue
            : viewModel.ShowLyrics && viewModel.IsMusic ? HubPlayerAction.Lyrics
            : null;
        ShowPage(wanted, animate: true);
    }

    private void ShowPage(HubPlayerAction? page, bool animate)
    {
        if (page == shownPage) return;
        var previous = shownPage;
        shownPage = page;
        if (page is null) Close(animate);
        FollowPage();
        if (page is not null)
        {
            var content = PageFor(page.Value);
            foreach (var other in pages.Values) other.Visibility = (other == content).ToVisibility();
            if (page == HubPlayerAction.Lyrics) MountLyrics();
            if (page == HubPlayerAction.Queue) queueView?.ShowFromTop();
            if (previous is null) Open();
            else
            {
                ArrangeInPlace();
                HoverAnimation.SlideInX(content);
            }
        }
        RunWaveform();
        if (previous == HubPlayerAction.Settings || page == HubPlayerAction.Settings)
            SettingsShownChanged?.Invoke(page == HubPlayerAction.Settings);
    }

    private void FollowPage()
    {
        // One takes its picture away before the other gives its own, as they share the place it is in.
        var isLyrics = shownPage == HubPlayerAction.Lyrics;
        if (isLyrics) pageEdge.Follow(null);
        else lyricsEdge.Follow(null);
        if (isLyrics) lyricsEdge.Follow(viewModel.SidebarElement);
        else pageEdge.Follow(shownPage is { } page ? PageFor(page) : null);
    }

    private void Open()
    {
        var opening = Visibility != Visibility.Visible;
        if (opening) Width = Math.Clamp(PlayerSettingsStore.Instance.SidebarWidth ?? DefaultWidth, MinWidth, WidestWidth);
        var before = ReservedWidth;
        Arrange();
        // Still sliding out: come back from there. Otherwise start just outside the window.
        var from = opening ? PanelWidth + EdgeGap : motion.Current(Slide, nameof(TranslateTransform.X), 0);
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        Settle(from, 0, ReservedWidth - before, animate: true, OnSettled);
    }

    private void Close(bool animate)
    {
        IsHitTestVisible = false;
        SetPinnedBackdropWidth(0);
        var from = motion.Current(Slide, nameof(TranslateTransform.X), 0);
        var away = ActualWidth + EdgeGap;
        Settle(from, away, TakeRoom(), animate, () =>
        {
            if (shownPage is null) Visibility = Visibility.Collapsed;
        });
    }

    private void RememberWidth()
    {
        if (shownPage is not null && Width > 0) PlayerSettingsStore.Instance.SidebarWidth = PanelWidth;
    }

    private FrameworkElement PageFor(HubPlayerAction page)
    {
        if (pages.TryGetValue(page, out var existing)) return existing;
        var panel = new Grid { Padding = new Thickness(8, 16, 16, 0) };
        switch (page)
        {
            case HubPlayerAction.Queue:
                panel.Padding = default;
                queueView = new QueueView(viewModel, () => menus.QueueNavigation);
                panel.Children.Add(queueView);
                break;
            case HubPlayerAction.Lyrics:
                panel.Padding = new Thickness(0, 16, 4, 0);
                break;
            case HubPlayerAction.Settings:
                settingsView = new SettingsView(viewModel, onThemeChanged, compactSidebar: true, showTitle: false);
                SidebarPanelLook.Fill(panel, settingsView, Strings.Get("Settings_Title.Text"), viewModel, () => Toggle(HubPlayerAction.Settings));
                break;
            case HubPlayerAction.Video:
                // The controls are taller than a small window.
                var content = new ScrollViewer { Content = VideoEnhancementsFlyout.CreateContent(viewModel) };
                SidebarPanelLook.Fill(panel, content, Strings.Get("Menu_Video_Settings.Text"), viewModel, () => Toggle(HubPlayerAction.Video));
                break;
        }
        pages[page] = panel;
        Pages.Children.Add(panel);
        return panel;
    }

    private void MountLyrics()
    {
        if (!pages.TryGetValue(HubPlayerAction.Lyrics, out var page)) return;
        var panel = (Grid)page;
        var element = viewModel.SidebarElement;
        if (panel.Children.Count == 1 && panel.Children[0] == element) return;
        panel.Children.Clear();
        if (element is null) return;
        LyricsPlace.Keep(element);
        panel.Children.Add(element);
        FollowPage();
        // It may have last been measured somewhere it could not be seen.
        element.InvalidateMeasure();
    }

    private void RunWaveform() => queueView?.SetWaveformRunning(viewModel.IsPlaying && shownPage == HubPlayerAction.Queue);
}
