using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Rise.App.Player.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Windows.System;

namespace Rise.App.Player;

public sealed partial class PlayerPage : UserControl, IDisposable
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer timer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer hoverTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer overlayHideTimer;
    private readonly SidebarColumnController sidebarColumn;
    private QueueListAnimator? queueAnimator;
    private double lastMusicShiftX;
    private double lastMusicShiftY = double.NaN;
    private MediaProperties? lastTrackProps;
    private CancellationTokenSource? animatedArtCts;
    private readonly IntPtr windowHandle;
    private readonly PlayerMenus menus;
    private AdvancedConsoleWindow? advancedConsoleWindow;
    private long lastInteraction = System.Diagnostics.Stopwatch.GetTimestamp();
    private long leftTimestamp;
    private bool keyboardControls;
    private bool touchControls;
    private bool pointerInside;
    private int openFlyouts;
    private bool controlsHiding;
    private Point lastPointer;
    private double lastCompactTargetY = double.NaN;
    private PlayerPageMetrics pageMetrics;
    private bool hasAppliedMetrics;

    public PlayerViewModel ViewModel { get; }
    internal bool ControlsRevealed { get; private set; } = true;
    internal event EventHandler? ControlsRevealedChanged;
    internal Flyout OpenFlyout => OpenFilesFlyout;
    internal PlayerMenus Menus => menus;
    internal void HideMenus() { menus.Hide(); OpenFilesFlyout.Hide(); }
    internal bool CaptionNeedsLightForeground(double width, double height) =>
        VideoView.CaptionNeedsLightForeground(width, height, VideoHoverOverlay.Visibility == Visibility.Visible);
    internal bool TitleNeedsLightForeground(double width, double height) =>
        VideoView.CaptionNeedsLightForeground(width, height, VideoHoverOverlay.Visibility == Visibility.Visible, 0);

    public PlayerPage(PlayerViewModel viewModel, IntPtr owner)
    {
        windowHandle = owner;
        ViewModel = viewModel;
        InitializeComponent();
        ViewModel.SubscribeExtensionViews();
        ViewModel.ExtensionsReloaded += ViewModel.SubscribeExtensionViews;
        ViewModel.ExtensionsReloaded += OnExtensionsReloaded;
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PlayerViewModel.SidebarElement)) OnSidebarElementChanged(ViewModel.SidebarElement);
        };
        sidebarColumn = new SidebarColumnController(
            PanelColumn, SidebarHost, SidebarTransform, PanelSplitter, WindowLayout, Root,
            DispatcherQueue.CreateTimer());
        sidebarColumn.Finished += CollapseClosedPanels;
        menus = new PlayerMenus(viewModel, owner, ToggleVideoPanel, ToggleSettingsPanelFromMenu, ShowBarFlyoutFromMenu);
        Transport.Menus = menus;
        Transport.SettingsRequested += OnSettingsPanelRequested;
        Transport.LyricsRequested += OnLyricsRequested;
        Transport.QueueRequested += (_, _) => ViewModel.ToggleQueueCommand.Execute(null);
        Transport.ShareRequested += (_, _) => _ = menus.ShareCurrent();
        Transport.CastRequested += (_, _) => CastFlyoutHelper.ShowCastFlyout(Transport.CastAnchor, ViewModel);
        Transport.OpenRequested += (_, _) => OpenFilesFlyout.ShowAt(Transport.OpenAnchor);
        Transport.VideoFitMenuRequested += (_, _) => Transport.ShowVideoFitMenu(menus.Aspect);
        ViewModel.AdvancedConsoleRequested += OnAdvancedConsoleRequested;
        ViewModel.VisualisationChanging += (_, _) => AnimateVisualiserTransition(fadeOut: true);
        ViewModel.VisualisationChanged += (_, _) => AnimateVisualiserTransition(fadeOut: false);
        ViewModel.PlaybackEnded += OnPlaybackEnded;
        UpdatePanelBackgrounds();
        Loaded += (_, _) =>
        {
            UpdatePanelBackgrounds();
            UpdateControls();
            UpdateArtworkPlayStateAnimation(animate: false);
        };
        ActualThemeChanged += (_, _) => UpdatePanelBackgrounds();
        WindowLayout.ActualThemeChanged += (_, _) => UpdatePanelBackgrounds();
        PlayerSettingsStore.Instance.AppThemeChanged += OnAppThemeChanged;
        WindowLayout.SizeChanged += (_, _) => ApplyResponsiveLayout();
        WindowLayout.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnWindowPointerPressed), true);
        SeekBar.ScrubTooltipRequested += (_, args) => OnScrubTooltipRequested(args);
        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.Tick += (_, _) => { if (!SeekBar.IsScrubbing) ViewModel.Refresh(); };
        hoverTimer = DispatcherQueue.CreateTimer();
        hoverTimer.Interval = TimeSpan.FromMilliseconds(100);
        hoverTimer.Tick += (_, _) => UpdateHover();
        overlayHideTimer = DispatcherQueue.CreateTimer();
        overlayHideTimer.Interval = TimeSpan.FromMilliseconds(600);
        overlayHideTimer.IsRepeating = false;
        overlayHideTimer.Tick += (_, _) => HideTransportOverlays();
        ViewModel.PropertyChanged += OnViewModelChanged;
        ApplySubtitleOverlayStyle(ViewModel.CurrentSubtitleStyle);
        ViewModel.QueueChanged += (_, _) => OnQueueRefreshed();
        ViewModel.ControlsVisibilityChanged += (_, _) => UpdateControls();
        ViewModel.QueueShuffleChanging += (_, _) => AnimateQueueShuffle();
        MediaSpace.SizeChanged += (_, _) => { UpdateVideoBounds(); UpdateControls(); };
        Root.SizeChanged += (_, _) => ApplyResponsiveLayout();
        Root.LayoutUpdated += (_, _) => UpdateVideoBounds();
        VideoView.AddHandler(UIElement.RightTappedEvent, new RightTappedEventHandler(OnVideoRightTapped), true);
        VideoView.AddHandler(UIElement.TappedEvent, new TappedEventHandler(OnVideoTapped), true);
        VideoView.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(OnVideoDoubleTapped), true);
        VideoArea.PointerPressed += OnSphericalPointerPressed;
        VideoArea.PointerMoved += OnSphericalPointerMoved;
        VideoArea.PointerReleased += OnSphericalPointerReleased;
        VideoArea.PointerCaptureLost += OnSphericalPointerReleased;
        VideoArea.PointerWheelChanged += OnSphericalPointerWheel;
        foreach (var flyout in menus.Flyouts) TrackFlyout(flyout);
        TrackFlyout(OpenFilesFlyout);
        // The toolkit splitter has no drag-complete event, so save when the pointer is released over it.
        PanelSplitter.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => sidebarColumn.RememberWidth()), handledEventsToo: true);
        PanelSplitter.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => sidebarColumn.RememberWidth()), handledEventsToo: true);
        ApplyResponsiveLayout();
        UpdateControls();
    }

    public void AttachRenderer(MpvPlaybackService playback) => VideoView.Attach(playback);

    private void TrackFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase flyout)
    {
        flyout.Opened += (_, _) => { openFlyouts++; RecordInteraction(); UpdateControls(); };
        flyout.Closed += (_, _) => { openFlyouts = Math.Max(0, openFlyouts - 1); RecordInteraction(); UpdateHover(); };
    }

    // The overlay replaces mpv's subtitle drawing, so every style option is applied here.
    internal void ApplySubtitleOverlayStyle(PlayerSettings.SubtitleStyle style)
    {
        SubtitleStyling.ApplyText(SubtitleOverlayText, SubtitleShadowText, SubtitleShadowOffset, style);
        SubtitleStyling.ApplyDropShadow(SubtitleOverlayText, style);
        SecondarySubtitleOverlayText.FontSize = SubtitleOverlayText.FontSize;
        SecondarySubtitleOverlayText.FontFamily = SubtitleOverlayText.FontFamily;
        SecondarySubtitleOverlayText.Foreground = SubtitleOverlayText.Foreground;
        SubtitleOverlay.Padding = new Thickness(style.Padding);
        SubtitleOverlay.CornerRadius = new CornerRadius(style.CornerRadius);
        UpdateSubtitleOverlayMargin(style);
        SubtitleOverlay.Background = SubtitleStyling.BoxBackground(style);
    }

    private void UpdateSubtitleOverlayMargin(PlayerSettings.SubtitleStyle style)
    {
        var side = hasAppliedMetrics ? pageMetrics.SubtitleSideMargin : 24;
        SubtitleOverlay.Margin = new Thickness(side, 0, side, style.BottomMargin);
    }

    // Keeps the player chrome, artwork and overlays inside the content column at every window size.
    private void ApplyResponsiveLayout()
    {
        if (WindowLayout.ActualWidth <= 0 || WindowLayout.XamlRoot is null) return;
        var columnWidth = WindowLayout.ColumnDefinitions[0].ActualWidth;
        var metrics = ResponsiveLayout.ForPlayerPage(WindowLayout.ActualWidth, columnWidth);
        if (hasAppliedMetrics && metrics == pageMetrics) return;
        pageMetrics = metrics;
        hasAppliedMetrics = true;

        ViewModel?.SetCompactLayout(metrics.CompactLayout);

        var padding = new Thickness(metrics.PagePadding);
        if (Root.Padding != padding) Root.Padding = padding;
        var controlsPadding = new Thickness(metrics.ControlsPadding);
        if (ControlsSurface.Padding != controlsPadding) ControlsSurface.Padding = controlsPadding;
        var overlayMargin = new Thickness(metrics.HorizontalMargin, 0, metrics.HorizontalMargin, 0);
        if (PlayerOverlays.Margin != overlayMargin) PlayerOverlays.Margin = overlayMargin;
        var cardMargin = new Thickness(metrics.CardMargin);
        if (CompactTrackCard != null && CompactTrackCard.Margin != cardMargin) CompactTrackCard.Margin = cardMargin;
        var musicMargin = new Thickness(metrics.MusicMargin);
        if (MusicNowPlaying.Margin != musicMargin) MusicNowPlaying.Margin = musicMargin;
        var introMargin = new Thickness(0, 0, metrics.CompactLayout ? 8 : 24, 22);
        if (SkipIntroButton.Margin != introMargin) SkipIntroButton.Margin = introMargin;

        UpdateSubtitleOverlayMargin(ViewModel?.CurrentSubtitleStyle ?? PlayerSettings.SubtitleStyle.Default);
        UpdateVideoBounds();
        UpdateMusicNowPlayingShift();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PlayerViewModel.VideoAspect)) UpdateControls();
        if (args.PropertyName == nameof(PlayerViewModel.CurrentSubtitleStyle)) ApplySubtitleOverlayStyle(ViewModel.CurrentSubtitleStyle);
        if (args.PropertyName == nameof(PlayerViewModel.IsFullScreen))
        {
            RecordInteraction();
            UpdateControls();
        }
        if (args.PropertyName == nameof(PlayerViewModel.HasMedia))
        {
            if (ViewModel.HasMedia) RecordInteraction();
            if (!ViewModel.HasMedia) { menus.Hide(); _ = ViewModel.RefreshDiscAvailabilityAsync(); }
            SyncTimers();
            UpdateWaveformAnimation();
        }
        if (args.PropertyName is nameof(PlayerViewModel.IsImmersive) or nameof(PlayerViewModel.IsVisualising))
        {
            keyboardControls = false;
            touchControls = false;
            SyncTimers();
            Root.RequestedTheme = (ViewModel.Properties?.IsVideo == true || ViewModel.IsVisualising) ? ElementTheme.Dark : ElementTheme.Default;
            Root.RowSpacing = 0;
            ControlsSurface.CornerRadius = new CornerRadius(12);
            PlaybackControls.RowSpacing = 0;
            SeekBar.Margin = new Thickness(0, 0, 0, 8);
            UpdatePanelBackgrounds();
            RecordInteraction();
            ControlsSurface.Padding = new Thickness(16);
            UpdateHover();
            UpdateVideoBounds();
        }
        if (args.PropertyName == nameof(PlayerViewModel.ShowQueue))
        {
            if (ViewModel.ShowQueue && ViewModel.HasMedia)
            {
                var queuePanel = EnsureQueuePanel();
                if (queuePanel.Tag is not true)
                {
                    queuePanel.Tag = true;
                    SidebarHoverHeader.Attach(queuePanel, LegacyQueueGrid, Strings.Get("Transport_Queue.AutomationProperties.Name"), () => ViewModel.ToggleQueueCommand.Execute(null));
                }
                ShowSidebarPage(queuePanel);
            }
            else if (QueuePanel is { Visibility: Visibility.Visible } queuePanel)
            {
                HideSidebarPage(queuePanel);
            }
            UpdateControls();
            UpdateMusicNowPlayingShift();
            UpdateWaveformAnimation();
        }
        if (args.PropertyName == nameof(PlayerViewModel.ShowLyrics))
        {
            var lyricsOpen = ViewModel.ShowLyrics && ViewModel.IsMusic;
            if (lyricsOpen) ShowSidebarPage(EnsureLyricsPanel());
            else if (LyricsPanel is { } lyricsPanel) HideSidebarPage(lyricsPanel);
            UpdateControls();
            UpdateMusicNowPlayingShift();
        }
        if (args.PropertyName is nameof(PlayerViewModel.HasMedia) or nameof(PlayerViewModel.ShowProperties)
            or nameof(PlayerViewModel.ArtworkVisibility) or nameof(PlayerViewModel.Properties)
            or nameof(PlayerViewModel.UsesDarkVisualiserOverlay)
            or nameof(PlayerViewModel.VisualiserMode) or nameof(PlayerViewModel.IsVisualising)
            or nameof(PlayerViewModel.IsPlaying))
        {
            if (args.PropertyName == nameof(PlayerViewModel.IsPlaying))
            {
                SyncTimers();
                UpdateWaveformAnimation();
                UpdateArtworkPlayStateAnimation(animate: true);
            }
            UpdateControls();
            UpdatePanelBackgrounds();
            UpdateMusicNowPlayingShift();
            if (args.PropertyName == nameof(PlayerViewModel.Properties))
                AnimateTrackChange(ViewModel.Properties);
        }
        }

    private void RecordInteraction() => lastInteraction = System.Diagnostics.Stopwatch.GetTimestamp();

    private void OnAppThemeChanged(ElementTheme _)
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            RequestedTheme = ElementTheme.Default;
            UpdatePanelBackgrounds();
        }
        else
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                RequestedTheme = ElementTheme.Default;
                UpdatePanelBackgrounds();
            });
        }
    }

    private void UpdateOmbreTheme()
    {
        var light = WindowLayout.ActualTheme == ElementTheme.Light && ViewModel.Properties?.IsVideo != true && !ViewModel.IsVisualising;
        var palette = PlayerThemePalette.Ombre(light);
        TopOmbreBorder.Background = CreateOmbreBrush(ToColor(palette.TopStart), ToColor(palette.TopEnd));
        BottomOmbreBorder.Background = CreateOmbreBrush(ToColor(palette.BottomStart), ToColor(palette.BottomEnd));
    }

    private static LinearGradientBrush CreateOmbreBrush(Windows.UI.Color start, Windows.UI.Color end) => new()
    {
        StartPoint = new Windows.Foundation.Point(0, 0),
        EndPoint = new Windows.Foundation.Point(0, 1),
        GradientStops =
        {
            new GradientStop { Color = start, Offset = 0 },
            new GradientStop { Color = end, Offset = 1 },
        },
    };

    private static Windows.UI.Color ToColor(ArgbColor color) =>
        Windows.UI.Color.FromArgb(color.Alpha, color.Red, color.Green, color.Blue);

    private static void SetSquareSize(FrameworkElement element, double size)
    {
        if (Math.Abs(element.Width - size) > 0.5) element.Width = size;
        if (Math.Abs(element.Height - size) > 0.5) element.Height = size;
    }

    private void UpdatePanelBackgrounds()
    {
        UpdateOmbreTheme();
        ControlsSurface.Background = null;
        MusicNowPlaying.RequestedTheme = ViewModel.UsesDarkVisualiserOverlay ? ElementTheme.Dark : ElementTheme.Default;
        var transparentVis = ViewModel.HasMedia && ViewModel.Properties?.IsVideo != true && ViewModel.EffectiveTransparentVisualiserBackground;
        VideoArea.Background = transparentVis ? null : new SolidColorBrush(Microsoft.UI.Colors.Black);

        var acrylic = PlayerThemePalette.Visualiser(WindowLayout.ActualTheme == ElementTheme.Light);
        VisualiserAcrylicBrush.TintColor = ToColor(acrylic.Tint);
        VisualiserAcrylicBrush.FallbackColor = ToColor(acrylic.Fallback);
        VisualiserAcrylicBrush.TintOpacity = acrylic.TintOpacity;
        VisualiserAcrylicBrush.TintLuminosityOpacity = acrylic.TintLuminosityOpacity;

        // Only force a theme where the panel sits on a fixed dark surface; otherwise follow the app theme.
        var darkCards = ViewModel.Properties?.IsVideo == true || (ViewModel.IsVisualising && !transparentVis);
        var cardTheme = darkCards ? ElementTheme.Dark : ElementTheme.Default;

        if (QueuePanel is not null) QueuePanel.RequestedTheme = cardTheme;
        if (LyricsPanel is not null) LyricsPanel.RequestedTheme = cardTheme;
    }

    private void UpdateVideoBounds()
    {
        if (MediaSpace.XamlRoot is null || WindowLayout.XamlRoot is null) return;
        var margin = new Thickness(0);
        if (!ViewModel.IsImmersive)
        {
            var origin = MediaSpace.TransformToVisual(WindowLayout).TransformPoint(new Windows.Foundation.Point(0, 0));
            margin = new Thickness(Math.Max(0, origin.X), Math.Max(0, origin.Y),
                Math.Max(0, WindowLayout.ActualWidth - origin.X - MediaSpace.ActualWidth),
                Math.Max(0, WindowLayout.ActualHeight - origin.Y - MediaSpace.ActualHeight));
        }
        Grid.SetRow(VideoArea, 0);
        Grid.SetRowSpan(VideoArea, 2);
        if (VideoArea.Margin != margin) VideoArea.Margin = margin;
        var columnWidth = Math.Max(0, WindowLayout.ColumnDefinitions[0].ActualWidth);
        var contentWidth = Math.Max(0, columnWidth - Root.Padding.Left - Root.Padding.Right);
        var sizes = PlayerArtworkSizing.Calculate(contentWidth, WindowLayout.ActualHeight);
        if (CompactArtworkFrame != null) SetSquareSize(CompactArtworkFrame, sizes.CompactArtwork);
        if (CompactArtwork != null) SetSquareSize(CompactArtwork, sizes.CompactArtwork);
        var cardMargin = hasAppliedMetrics ? pageMetrics.CardMargin : 20;
        if (CompactTrackCard != null) CompactTrackCard.MaxWidth = Math.Max(140, Math.Min(sizes.CompactCardMaxWidth, columnWidth - cardMargin * 2));
    }

    private void UpdateHover()
    {
        // XAML pointer events don't cover native caption buttons or flyout windows.
        if (!GetCursorPos(out var point) || !GetWindowRect(windowHandle, out var rect))
        {
            System.Diagnostics.Debug.WriteLine("Unable to determine window hover state.");
            return;
        }
        var underPointer = WindowFromPoint(point);
        var inside = WindowHoverRules.IsInside(point.X, point.Y, rect.Left, rect.Top, rect.Right, rect.Bottom)
            && (underPointer == windowHandle || IsChild(windowHandle, underPointer));
        if (inside)
        {
            leftTimestamp = 0;
            if (!pointerInside || point.X != lastPointer.X || point.Y != lastPointer.Y)
            {
                keyboardControls = false;
                touchControls = false;
                RecordInteraction();
            }
        }
        else if (pointerInside)
        {
            leftTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        lastPointer = point;
        pointerInside = inside;
        UpdateControls();
    }

    // The XamlRoot can be detached while the window is loading or closing, and WinRT throws in that state.
    private object? FocusedElement()
    {
        var root = WindowLayout.XamlRoot;
        if (root == null) return null;
        return FocusManager.GetFocusedElement(root);
    }

    // Moves bottom-anchored video overlays up by the controls' height while the controls are shown, so they stay above them.
    private void LiftAboveControls(FrameworkElement element, bool controlsShown)
    {
        var target = ControlsLiftOffsets.CompactCard(controlsShown, ControlsHeight, ControlsLiftGap);
        if (element.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            element.RenderTransform = transform;
        }
        if (Math.Abs(transform.Y - target) < 0.5) return;
        HoverAnimation.AnimateY(element, target);
    }

    private const double ControlsLiftGap = 12;
    private static readonly TimeSpan LeaveGrace = TimeSpan.FromSeconds(2);

    private double ControlsHeight => ControlsSurface.ActualHeight > 0 ? ControlsSurface.ActualHeight : 116;

    private void RevealControlsSurface()
    {
        var animate = ControlsSurface.Visibility != Visibility.Visible || controlsHiding;
        controlsHiding = false;
        ControlsSurface.Visibility = Visibility.Visible;
        ControlsSurface.IsHitTestVisible = true;
        VideoHoverOverlay.Visibility = Visibility.Visible;
        if (!animate) return;
        HoverAnimation.SlideIn(ControlsSurface);
        HoverAnimation.FadeIn(VideoHoverOverlay);
    }

    private void HideControlsSurface()
    {
        controlsHiding = true;
        ControlsSurface.IsHitTestVisible = false;
        HideSeekToolTip();
        if (VideoHoverOverlay.Visibility == Visibility.Visible)
        {
            HoverAnimation.FadeOut(VideoHoverOverlay, () =>
            {
                if (!controlsHiding) return;
                VideoHoverOverlay.Visibility = Visibility.Collapsed;
            });
        }
        HoverAnimation.SlideOut(ControlsSurface, () =>
        {
            if (!controlsHiding) return;
            ControlsSurface.Visibility = Visibility.Collapsed;
            VideoHoverOverlay.Visibility = Visibility.Collapsed;
            controlsHiding = false;
        });
    }

    private void UpdateControls()
    {
        var dismissSeconds = PlayerSettingsStore.Instance.LoadControlsDismissSeconds();
        var reveal = ControlsRevealPolicy.ShouldReveal(new ControlsRevealInput(
            HasMedia: ViewModel.HasMedia,
            IsPlaying: ViewModel.IsPlaying,
            ControlsShowWhenPaused: PlayerSettingsStore.Instance.LoadControlsShowWhenPaused(),
            PointerInside: pointerInside,
            Leaving: !pointerInside && leftTimestamp != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(leftTimestamp) < LeaveGrace,
            Active: dismissSeconds == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(lastInteraction) < TimeSpan.FromSeconds(dismissSeconds),
            KeyboardControls: keyboardControls,
            TouchControls: touchControls,
            KeyboardFocus: keyboardControls && FocusedElement() is Control { FocusState: FocusState.Keyboard },
            OpenFlyouts: openFlyouts,
            Scrubbing: SeekBar.IsScrubbing,
            ShowProperties: ViewModel.ShowProperties,
            IsBusy: ViewModel.IsBusy,
            HasError: ViewModel.Error.Length > 0));
        var visible = ViewModel.HasMedia && reveal;
        LiftAboveControls(SubtitleOverlay, visible);
        LiftAboveControls(SkipIntroButton, visible);
        switch (ControlsSurfaceRules.Decide(ViewModel.HasMedia, reveal, ControlsSurface.Visibility == Visibility.Visible, controlsHiding))
        {
            case ControlsSurfaceAction.Reveal:
                RevealControlsSurface();
                break;
            case ControlsSurfaceAction.Keep:
                controlsHiding = false;
                VideoHoverOverlay.Visibility = Visibility.Visible;
                break;
            case ControlsSurfaceAction.Hide:
                HideControlsSurface();
                break;
            case ControlsSurfaceAction.Collapse:
                controlsHiding = false;
                ControlsSurface.Visibility = Visibility.Collapsed;
                VideoHoverOverlay.Visibility = Visibility.Collapsed;
                HideSeekToolTip();
                break;
        }
        if (ViewModel.IsVisualising)
        {
            var card = EnsureCompactTrackCard();
            var firstShow = card.Visibility != Visibility.Visible;
            card.Visibility = Visibility.Visible;
            var targetY = ControlsLiftOffsets.CompactCard(reveal, ControlsHeight, ControlsLiftGap);
            if (firstShow || ControlsLiftOffsets.ShouldAnimate(targetY, lastCompactTargetY))
            {
                lastCompactTargetY = targetY;
                HoverAnimation.AnimateY(card, targetY);
            }
        }
        else
        {
            if (CompactTrackCard != null) CompactTrackCard.Visibility = Visibility.Collapsed;
            lastCompactTargetY = double.NaN;
        }
        if (ViewModel.ArtworkVisibility == Visibility.Visible)
        {
            var sliderHeight = SeekBar.ActualHeight > 0 ? SeekBar.ActualHeight : 32;
            var musicTargetY = ControlsLiftOffsets.MusicCard(reveal, sliderHeight);
            if (ControlsLiftOffsets.ShouldAnimate(musicTargetY, lastMusicShiftY))
            {
                lastMusicShiftY = musicTargetY;
                HoverAnimation.AnimateY(MusicNowPlaying, musicTargetY, 220);
            }
        }
        else
        {
            lastMusicShiftY = double.NaN;
        }
        if (ControlsRevealed != reveal)
        {
            ControlsRevealed = reveal;
            UpdateDockedPanelChrome(reveal);
            ControlsRevealedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void HandleSpaceKey(KeyRoutedEventArgs args)
    {
        if (!ViewModel.HasMedia) return;
        keyboardControls = true;
        RecordInteraction();
        UpdateControls();
        TogglePlayPauseWithOverlay();
        args.Handled = true;
    }

    internal void HandleKeyDown(KeyRoutedEventArgs args)
    {
        if (FocusedElement() is TextBox) return;
        if (HandleCtrlShortcut(args)) return;
        if (ViewModel.HasMedia)
        {
            keyboardControls = true;
            RecordInteraction();
            UpdateControls();
        }
        if (args.Key == VirtualKey.Tab && ViewModel.HasMedia && FocusedElement() is not Control)
        {
            Transport.FocusPlayPause();
            args.Handled = true;
            return;
        }
        if (!ViewModel.HasMedia) return;
        var focused = FocusedElement();
        switch (args.Key)
        {
            case VirtualKey.Space:
                TogglePlayPauseWithOverlay();
                args.Handled = true;
                break;
            case VirtualKey.K:
                ViewModel.TogglePauseCommand.Execute(null);
                args.Handled = true;
                break;
            case VirtualKey.P:
                TogglePlayPauseWithOverlay();
                args.Handled = true;
                break;
            case VirtualKey.Left when focused is not Slider:
                ViewModel.SeekByArrow(forward: false);
                ShowTransportOverlay(SeekBackOverlay);
                args.Handled = true;
                break;
            case VirtualKey.Right when focused is not Slider:
                ViewModel.SeekByArrow(forward: true);
                ShowTransportOverlay(SeekForwardOverlay);
                args.Handled = true;
                break;
            case VirtualKey.J:
                ViewModel.SeekBackCommand.Execute(null);
                args.Handled = true;
                break;
            case VirtualKey.L:
                ViewModel.SeekForwardCommand.Execute(null);
                args.Handled = true;
                break;
            case VirtualKey.Up when focused is not Slider:
                ViewModel.Volume = Math.Clamp(ViewModel.Volume + 5, 0, 100);
                args.Handled = true;
                break;
            case VirtualKey.Down when focused is not Slider:
                ViewModel.Volume = Math.Clamp(ViewModel.Volume - 5, 0, 100);
                args.Handled = true;
                break;
            case VirtualKey.M:
                ViewModel.ToggleMuteCommand.Execute(null);
                args.Handled = true;
                break;
            case VirtualKey.Q:
                ViewModel.ToggleQueueCommand.Execute(null);
                args.Handled = true;
                break;
            case VirtualKey.S when ViewModel.Properties?.IsVideo == true:
                ViewModel.SaveSnapshotAsCommand.Execute(null);
                args.Handled = true;
                break;
        }
    }

    private bool HandleCtrlShortcut(KeyRoutedEventArgs args)
    {
        var ctrl = IsKeyDown(VirtualKey.Control);
        var shift = IsKeyDown(VirtualKey.Shift);
        if (ctrl && !shift && args.Key == VirtualKey.K && ViewModel.HasMedia)
        {
            CastFlyoutHelper.ShowCastFlyout(Transport.CastAnchor, ViewModel);
            args.Handled = true;
            return true;
        }
        if (ExtensionMenuRegistry.FindShortcut(args.Key, ctrl, shift) is { } shortcut)
        {
            _ = shortcut.Host.Request(shortcut.Item.Command);
            args.Handled = true;
            return true;
        }
        if (!ViewModel.TryHandleShortcut(args.Key, ctrl, shift)) return false;
        if (args.Key == VirtualKey.P && !shift && ViewModel.HasMedia)
        {
            PlayPauseOverlayGlyph.Glyph = ViewModel.PlayPauseGlyph;
            ShowTransportOverlay(PlayPauseOverlay);
        }
        args.Handled = true;
        return true;
    }

    private static bool IsKeyDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void OnOpenFilesFlyoutOpening(object? sender, object args) => _ = ViewModel.RefreshDiscAvailabilityAsync();

    internal async System.Threading.Tasks.Task ShowWaitForDiscDialogAsync(bool dvd, XamlRoot? xamlRoot)
    {
        xamlRoot ??= XamlRoot;
        if (xamlRoot == null) return;

        var ring = new ProgressRing { Width = 22, Height = 22, IsActive = true };
        var label = new TextBlock
        {
            Text = dvd
                ? Strings.Get("Dvd_Insert_Body.Text")
                : Strings.Get("Cd_Insert_Body.Text"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Children = { ring, label }
        };

        var dialog = new ContentDialog
        {
            Title = dvd ? Strings.Get("Dvd_Insert_Title.Text") : Strings.Get("Cd_Insert_Title.Text"),
            Content = content,
            CloseButtonText = Strings.Get("Ui_Cancel.Text"),
            Background = (Brush)Application.Current.Resources["AcrylicBackgroundFillColorDefaultBrush"],
            XamlRoot = xamlRoot
        };

        string? detectedDrive = null;
        bool polling = false;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(800);
        timer.Tick += async (_, _) =>
        {
            if (polling) return;
            polling = true;
            try
            {
                var found = await System.Threading.Tasks.Task.Run(() => DiscHelper.FindReadyDrive(dvd)?.Name);
                if (!string.IsNullOrEmpty(found))
                {
                    detectedDrive = found;
                    timer.Stop();
                    dialog.Hide();
                }
            }
            catch (Exception ex)
            {
                // A failed poll is retried on the next tick; the dialog stays open until a drive is found or cancelled.
                AppLog.Append("crash.log", $"Disc poll failed: {ex.Message}");
            }
            finally { polling = false; }
        };
        timer.Start();

        try { await dialog.ShowAsync(); }
        finally { timer.Stop(); }

        if (!string.IsNullOrEmpty(detectedDrive))
        {
            if (dvd) await ViewModel.PlayDiscDriveAsync(true, detectedDrive);
            else await ViewModel.ShowAudioCdAsync(detectedDrive);
        }
    }

    private void OnOpenFlyoutItemClick(object sender, RoutedEventArgs args) => OpenFilesFlyout.Hide();

    private QueueItem? draggedQueueItem;

    private void OnQueueDragItemsStarting(object sender, DragItemsStartingEventArgs args)
    {
        draggedQueueItem = !ViewModel.QueueAlbumTabSelected && args.Items.Count == 1 && args.Items[0] is QueueItem item
            ? item
            : null;
    }

    private void OnQueueDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var item = draggedQueueItem;
        draggedQueueItem = null;
        if (item is null || ViewModel.QueueAlbumTabSelected || args.DropResult != Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move)
            return;
        var newIndex = ViewModel.QueueItems.IndexOf(item);
        if (newIndex >= 0 && newIndex != item.Index)
            ViewModel.MoveQueueItemTo(item.Index, newIndex);
    }

    private void OnQueueItemClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is QueueItem item) ViewModel.PlayQueueItemCommand.Execute(item);
    }

    private void OnQueueTabsSelectionChanged(object sender, SelectionChangedEventArgs args) =>
        ViewModel.QueueAlbumTabSelected = QueueTabs.SelectedIndex == 1 && QueueTabs.Visibility == Visibility.Visible;

    private void OnQueueRefreshed()
    {
        queueAnimator?.OnRefreshed();
    }

    private void AnimateQueueShuffle()
    {
        if (QueuePanel is not { Visibility: Visibility.Visible } || QueueList == null)
        {
            queueAnimator?.CancelShuffle();
            return;
        }
        queueAnimator?.Shuffle(OnQueueRefreshed);
    }

    private void OnRemoveQueueItemClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: QueueItem item }) ViewModel.RemoveQueueItemCommand.Execute(item);
    }

    private void OnQueuePlayPauseClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: QueueItem item }) ViewModel.PlayOrTogglePauseQueueItem(item);
        else ViewModel.PlayOrTogglePauseQueueItem(null);
    }

    private void OnMoveQueueItemUpClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: QueueItem item }) ViewModel.MoveQueueItemUpCommand.Execute(item);
    }

    private void OnMoveQueueItemDownClick(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: QueueItem item }) ViewModel.MoveQueueItemDownCommand.Execute(item);
    }

    private void OnQueueRowRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (sender is not Border { DataContext: QueueItem item }) return;
        args.Handled = true;
        var flyout = QueueMenus.ForItem(ViewModel, item);
        flyout.ShowAt((FrameworkElement)sender, args.GetPosition((FrameworkElement)sender));
    }

    private void OnQueueRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (args.Handled) return;
        var flyout = QueueMenus.ForArea(ViewModel);
        flyout.ShowAt(QueueList, args.GetPosition(QueueList));
    }

    private void OnQueueRowPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        if (sender is Border row) SetQueueRowHovered(row, true);
    }

    private void OnQueueRowPointerExited(object sender, PointerRoutedEventArgs args)
    {
        if (sender is Border row) SetQueueRowHovered(row, false);
    }

    private void SetQueueRowHovered(Border row, bool hovered) => queueAnimator?.SetRowHovered(row, hovered);

    private void StartWaveformAnimation() => queueAnimator?.StartWaveform();

    private void StopWaveformAnimation() => queueAnimator?.StopWaveform();

    // The waveform lives in the queue panel, so it only ticks while that panel is open and media is playing.
    private void UpdateWaveformAnimation()
    {
        if (ViewModel.HasMedia && ViewModel.IsPlaying && ViewModel.ShowQueue) StartWaveformAnimation();
        else StopWaveformAnimation();
    }

    private void OnPlaybackEnded(object? sender, EventArgs args)
    {
        touchControls = true;
        RecordInteraction();
        UpdateControls();
    }

    private void OnAdvancedConsoleRequested(object? sender, EventArgs args)
    {
        menus.Hide();
        if (advancedConsoleWindow is null)
        {
            advancedConsoleWindow = new AdvancedConsoleWindow(ViewModel);
            advancedConsoleWindow.Closed += (_, _) => advancedConsoleWindow = null;
        }
        advancedConsoleWindow.Activate();
    }

    private void OnSkipIntroClick(object sender, RoutedEventArgs args) => ViewModel.SkipIntro();

    private void OnVideoTapped(object sender, TappedRoutedEventArgs args)
    {
        if (!ViewModel.HasMedia || args.OriginalSource is TextBox) return;
        TogglePlayPauseWithOverlay();
        args.Handled = true;
    }

    private void OnVideoDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (!ViewModel.HasMedia || args.OriginalSource is TextBox) return;
        var x = args.GetPosition(VideoView).X;
        var isLeft = x < VideoView.ActualWidth / 2;
        if (isLeft) ViewModel.SeekBackCommand.Execute(null);
        else ViewModel.SeekForwardCommand.Execute(null);
        ShowTransportOverlay(isLeft ? SeekBackOverlay : SeekForwardOverlay);
        args.Handled = true;
    }

    // Dragging looks around a 360° video; the scroll wheel zooms. Both are ignored for ordinary video.
    private Windows.Foundation.Point? sphericalDragOrigin;

    private void OnSphericalPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!ViewModel.IsSphericalVideo) return;
        sphericalDragOrigin = args.GetCurrentPoint(VideoArea).Position;
        VideoArea.CapturePointer(args.Pointer);
    }

    private void OnSphericalPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (sphericalDragOrigin is not { } origin) return;
        var position = args.GetCurrentPoint(VideoArea).Position;
        var (yaw, pitch) = SphericalDrag.Delta(ViewModel.SphericalViewState.Fov, origin.X, origin.Y, position.X, position.Y, VideoArea.ActualWidth, VideoArea.ActualHeight);
        ViewModel.LookAround(yaw, pitch);
        sphericalDragOrigin = position;
    }

    private void OnSphericalPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        sphericalDragOrigin = null;
        VideoArea.ReleasePointerCaptures();
    }

    private void OnSphericalPointerWheel(object sender, PointerRoutedEventArgs args)
    {
        if (!ViewModel.IsSphericalVideo) return;
        var notches = args.GetCurrentPoint(VideoArea).Properties.MouseWheelDelta / 120.0;
        ViewModel.ZoomSphericalView(-notches * 5);
        args.Handled = true;
    }

    private void TogglePlayPauseWithOverlay()
    {
        ViewModel.TogglePauseCommand.Execute(null);
        PlayPauseOverlayGlyph.Glyph = ViewModel.PlayPauseGlyph;
        ShowTransportOverlay(PlayPauseOverlay);
    }

    private readonly Dictionary<UIElement, Microsoft.UI.Xaml.Media.Animation.Storyboard> overlayAnimations = new();
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? artworkScaleStoryboard;

    private void UpdateArtworkPlayStateAnimation(bool animate)
    {
        var target = ViewModel.IsPlaying ? 1.0 : 0.85;
        MusicArtworkFrame.Translation = ViewModel.IsPlaying
            ? new System.Numerics.Vector3(0, 0, 32)
            : System.Numerics.Vector3.Zero;
        MusicArtwork.SetAnimatedArtPlaying(ViewModel.IsPlaying);
        CompactArtwork?.SetAnimatedArtPlaying(ViewModel.IsPlaying);

        artworkScaleStoryboard?.Stop();
        artworkScaleStoryboard = null;
        centerTransitionStoryboard?.Stop();
        centerTransitionStoryboard = null;

        var fromX = MusicArtworkScale.ScaleX;
        var fromY = MusicArtworkScale.ScaleY;
        MusicArtworkScale.ScaleX = target;
        MusicArtworkScale.ScaleY = target;
        if (!animate || !IsLoaded) return;

        var duration = new Duration(TimeSpan.FromMilliseconds(280));
        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleX), fromX, target, duration, ease);
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleY), fromY, target, duration, ease);
        artworkScaleStoryboard = sb;
        sb.Completed += (_, _) => { if (artworkScaleStoryboard == sb) artworkScaleStoryboard = null; };
        sb.Begin();
    }

    // Shows one transport overlay with a zoom-in animation and restarts the auto-hide timer.
    private void ShowTransportOverlay(UIElement overlay)
    {
        HideTransportOverlays(except: overlay);
        if (overlayAnimations.TryGetValue(overlay, out var existing))
        {
            existing.Stop();
            overlayAnimations.Remove(overlay);
        }

        var scale = OverlayScaleFor(overlay);
        overlay.Visibility = Visibility.Visible;
        var duration = new Duration(TimeSpan.FromMilliseconds(180));
        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        AddOverlayAnimation(sb, overlay, nameof(UIElement.Opacity), 0.0, 1.0, duration, ease);
        AddOverlayAnimation(sb, scale, nameof(ScaleTransform.ScaleX), 0.75, 1.0, duration, ease);
        AddOverlayAnimation(sb, scale, nameof(ScaleTransform.ScaleY), 0.75, 1.0, duration, ease);
        overlay.Opacity = 1.0;
        scale.ScaleX = 1.0;
        scale.ScaleY = 1.0;
        overlayAnimations[overlay] = sb;
        sb.Completed += (_, _) =>
        {
            if (overlayAnimations.TryGetValue(overlay, out var current) && current == sb)
                overlayAnimations.Remove(overlay);
        };
        sb.Begin();

        overlayHideTimer.Stop();
        overlayHideTimer.Start();
    }

    private void HideTransportOverlays(UIElement? except = null)
    {
        foreach (var overlay in new UIElement[] { PlayPauseOverlay, SeekBackOverlay, SeekForwardOverlay })
        {
            if (overlay == except || overlay.Visibility != Visibility.Visible) continue;
            if (overlayAnimations.TryGetValue(overlay, out var existing))
            {
                existing.Stop();
                overlayAnimations.Remove(overlay);
            }

            var scale = OverlayScaleFor(overlay);
            var duration = new Duration(TimeSpan.FromMilliseconds(180));
            var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn };
            var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
            AddOverlayAnimation(sb, overlay, nameof(UIElement.Opacity), overlay.Opacity, 0.0, duration, ease);
            AddOverlayAnimation(sb, scale, nameof(ScaleTransform.ScaleX), scale.ScaleX, 0.75, duration, ease);
            AddOverlayAnimation(sb, scale, nameof(ScaleTransform.ScaleY), scale.ScaleY, 0.75, duration, ease);
            overlay.Opacity = 0.0;
            scale.ScaleX = 0.75;
            scale.ScaleY = 0.75;
            overlayAnimations[overlay] = sb;
            sb.Completed += (_, _) =>
            {
                if (!overlayAnimations.TryGetValue(overlay, out var current) || current != sb) return;
                overlayAnimations.Remove(overlay);
                overlay.Visibility = Visibility.Collapsed;
            };
            sb.Begin();
        }
    }

    private ScaleTransform OverlayScaleFor(UIElement overlay) =>
        ReferenceEquals(overlay, PlayPauseOverlay) ? PlayPauseOverlayScale
        : ReferenceEquals(overlay, SeekBackOverlay) ? SeekBackOverlayScale
        : SeekForwardOverlayScale;

    private Microsoft.UI.Xaml.Media.Animation.Storyboard? centerTransitionStoryboard;

    internal void AnimateCenterEntrance()
    {
        if (MusicNowPlaying.Visibility != Visibility.Visible) return;
        centerTransitionStoryboard?.Stop();
        artworkScaleStoryboard?.Stop();
        artworkScaleStoryboard = null;

        var targetScale = ViewModel.IsPlaying ? 1.0 : 0.85;
        MusicArtworkFrame.Opacity = 0;
        MusicArtworkScale.ScaleX = 0.82;
        MusicArtworkScale.ScaleY = 0.82;
        MusicInfoPanel.Opacity = 0;
        MusicInfoTransform.TranslateY = 24;
        MusicInfoTransform.ScaleX = 0.94;
        MusicInfoTransform.ScaleY = 0.94;

        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut };
        var artDuration = new Duration(TimeSpan.FromMilliseconds(320));
        var infoDuration = new Duration(TimeSpan.FromMilliseconds(320));
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();

        AddOverlayAnimation(sb, MusicArtworkFrame, nameof(UIElement.Opacity), 0, 1, artDuration, ease);
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleX), 0.88, targetScale, artDuration, ease);
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleY), 0.88, targetScale, artDuration, ease);

        AddOverlayAnimation(sb, MusicInfoPanel, nameof(UIElement.Opacity), 0, 1, infoDuration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.TranslateY), 16, 0, infoDuration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.ScaleX), 0.96, 1, infoDuration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.ScaleY), 0.96, 1, infoDuration, ease);

        MusicArtworkFrame.Opacity = 1;
        MusicArtworkScale.ScaleX = targetScale;
        MusicArtworkScale.ScaleY = targetScale;
        MusicInfoPanel.Opacity = 1;
        MusicInfoTransform.TranslateY = 0;
        MusicInfoTransform.ScaleX = 1;
        MusicInfoTransform.ScaleY = 1;

        centerTransitionStoryboard = sb;
        sb.Completed += (_, _) => { if (centerTransitionStoryboard == sb) centerTransitionStoryboard = null; };
        sb.Begin();
    }

    internal void AnimateCenterExit()
    {
        if (MusicNowPlaying.Visibility != Visibility.Visible) return;
        centerTransitionStoryboard?.Stop();
        artworkScaleStoryboard?.Stop();
        artworkScaleStoryboard = null;

        var ease = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn };
        var duration = new Duration(TimeSpan.FromMilliseconds(220));
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();

        AddOverlayAnimation(sb, MusicArtworkFrame, nameof(UIElement.Opacity), MusicArtworkFrame.Opacity, 0, duration, ease);
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleX), MusicArtworkScale.ScaleX, 0.88, duration, ease);
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleY), MusicArtworkScale.ScaleY, 0.88, duration, ease);

        AddOverlayAnimation(sb, MusicInfoPanel, nameof(UIElement.Opacity), MusicInfoPanel.Opacity, 0, duration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.TranslateY), MusicInfoTransform.TranslateY, 14, duration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.ScaleX), MusicInfoTransform.ScaleX, 0.96, duration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.ScaleY), MusicInfoTransform.ScaleY, 0.96, duration, ease);

        MusicArtworkFrame.Opacity = 0;
        MusicInfoPanel.Opacity = 0;

        centerTransitionStoryboard = sb;
        sb.Completed += (_, _) => { if (centerTransitionStoryboard == sb) centerTransitionStoryboard = null; };
        sb.Begin();
    }

    internal void ResetCenterVisual()
    {
        centerTransitionStoryboard?.Stop();
        centerTransitionStoryboard = null;
        MusicArtworkFrame.Opacity = 1;
        MusicInfoPanel.Opacity = 1;
        MusicInfoTransform.TranslateY = 0;
        MusicInfoTransform.ScaleX = 1;
        MusicInfoTransform.ScaleY = 1;
        UpdateArtworkPlayStateAnimation(animate: false);
    }

    private static void AddOverlayAnimation(
        Microsoft.UI.Xaml.Media.Animation.Storyboard storyboard,
        DependencyObject target,
        string property,
        double from,
        double to,
        Duration duration,
        Microsoft.UI.Xaml.Media.Animation.EasingFunctionBase ease,
        int beginMs = 0)
    {
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = from,
            To = to,
            Duration = duration,
            EnableDependentAnimation = true,
            EasingFunction = ease,
            FillBehavior = Microsoft.UI.Xaml.Media.Animation.FillBehavior.Stop,
            BeginTime = beginMs > 0 ? TimeSpan.FromMilliseconds(beginMs) : null,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, target);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, property);
        storyboard.Children.Add(anim);
    }

    private void OnVideoRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        if (!ViewModel.HasMedia || args.OriginalSource is TextBox) return;
        menus.Context.ShowAt(WindowLayout, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
        {
            Position = args.GetPosition(WindowLayout)
        });
        args.Handled = true;
    }

    private void OnWindowPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        RecordInteraction();
        if (ViewModel.HasMedia && args.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
        {
            touchControls = true;
            UpdateControls();
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);

    // SeekBar reports the time under the pointer or thumb; the page places the tooltip in its own window space.
    private void OnScrubTooltipRequested(ScrubTooltipEventArgs args)
    {
        if (args.Milliseconds is not { } milliseconds)
        {
            HideSeekToolTip();
            return;
        }
        var tooltip = EnsureSeekToolTip();
        SeekToolTipText.Text = PlaybackTiming.FormatTime((long)Math.Round(milliseconds));
        tooltip.Visibility = Visibility.Visible;
        tooltip.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var origin = SeekBar.TransformToVisual(WindowLayout).TransformPoint(new Windows.Foundation.Point(0, 0));
        var position = SeekToolTipLayout.Place(origin.X, origin.Y, args.SliderX, tooltip.DesiredSize.Width, tooltip.DesiredSize.Height, WindowLayout.ActualWidth);
        Canvas.SetLeft(tooltip, position.Left);
        Canvas.SetTop(tooltip, position.Top);
    }

    private void HideSeekToolTip()
    {
        if (SeekToolTip is not null) SeekToolTip.Visibility = Visibility.Collapsed;
    }

    private void AnimateTrackChange(MediaProperties? next)
    {
        _ = UpdateAnimatedArtAsync(next);
        if (next == null) { lastTrackProps = null; return; }
        var prev = lastTrackProps;
        lastTrackProps = next;
        if (prev == null || !TrackChangeSlide.ShouldAnimate(prev.Path, next.Path)) return;

        var sameArtwork = prev.AlbumArt != null && next.AlbumArt != null && prev.AlbumArt.SequenceEqual(next.AlbumArt);
        var sameAlbum = string.Equals(prev.Album, next.Album, StringComparison.OrdinalIgnoreCase);
        var sameArtist = string.Equals(prev.Artist, next.Artist, StringComparison.OrdinalIgnoreCase);
        var parts = TrackChangeSlide.Parts(sameArtwork, sameAlbum, sameArtist);
        var offset = TrackChangeSlide.Offset(ViewModel.LastNavigationDirection);

        if (parts.Title) SlideInTrackPart(TrackTitle, offset);
        if (parts.Artwork) SlideInTrackPart(MusicArtworkFrame, offset);
        if (parts.Album) SlideInTrackPart(TrackAlbum, offset);
        if (parts.Artist) SlideInTrackPart(TrackArtist, offset);
    }

    private async Task UpdateAnimatedArtAsync(MediaProperties? props)
    {
        animatedArtCts?.Cancel();
        animatedArtCts?.Dispose();
        var cts = animatedArtCts = new CancellationTokenSource();

        MusicArtwork.StopAnimatedArt();
        if (props == null || props.IsVideo || props.IsStream
            || string.IsNullOrWhiteSpace(props.Album) || string.IsNullOrWhiteSpace(props.Artist))
            return;

        IPlayerSettings settings = PlayerSettingsStore.Instance;
        if (!settings.AnimatedArt || !settings.InternetArtistArt) return;

        try
        {
            var media = await ArtistCardArtwork.LoadAlbumHeroMediaAsync(props.Album, props.Artist, settings, cts.Token);
            if (cts.IsCancellationRequested || media?.Video == null) return;
            MusicArtwork.StartAnimatedArt(media.Video);
        }
        catch (OperationCanceledException) { }
    }

    private static void SlideInTrackPart(UIElement element, double fromX)
    {
        DependencyObject transformTarget;
        string property;
        if (element.RenderTransform is CompositeTransform composite)
        {
            composite.TranslateX = fromX;
            transformTarget = composite;
            property = nameof(CompositeTransform.TranslateX);
        }
        else
        {
            var translate = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
            element.RenderTransform = translate;
            translate.X = fromX;
            transformTarget = translate;
            property = nameof(TranslateTransform.X);
        }
        element.Opacity = 0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(240));
        var sb = new Storyboard();

        var tx = new DoubleAnimation { From = fromX, To = 0, Duration = duration, EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(tx, transformTarget);
        Storyboard.SetTargetProperty(tx, property);
        sb.Children.Add(tx);
        if (transformTarget is CompositeTransform c) c.TranslateX = 0;
        else if (transformTarget is TranslateTransform t) t.X = 0;

        var op = new DoubleAnimation { From = 0, To = 1, Duration = duration, EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(op, element);
        Storyboard.SetTargetProperty(op, "Opacity");
        sb.Children.Add(op);
        element.Opacity = 1;

        sb.Begin();
    }

    private void AnimateVisualiserTransition(bool fadeOut)
    {
        var ease = new CubicEase { EasingMode = fadeOut ? EasingMode.EaseIn : EasingMode.EaseOut };
        var duration = new Duration(TimeSpan.FromMilliseconds(fadeOut ? 150 : 220));
        var sb = new Storyboard();

        void AddZoomFade(UIElement target, DependencyObject scaleTarget, double toOpacity, double toScale)
        {
            var op = new DoubleAnimation { To = toOpacity, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(op, target);
            Storyboard.SetTargetProperty(op, "Opacity");
            sb.Children.Add(op);

            var sx = new DoubleAnimation { To = toScale, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(sx, scaleTarget);
            Storyboard.SetTargetProperty(sx, "ScaleX");
            sb.Children.Add(sx);

            var sy = new DoubleAnimation { To = toScale, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(sy, scaleTarget);
            Storyboard.SetTargetProperty(sy, "ScaleY");
            sb.Children.Add(sy);
        }

        if (fadeOut)
        {
            if (MusicNowPlaying.Visibility == Visibility.Visible && ViewModel.VisualiserMode)
                AddZoomFade(MusicNowPlaying, MusicNowPlayingTransform, 0.0, 0.90);
            if (VideoArea.Visibility == Visibility.Visible)
                AddZoomFade(VideoArea, VideoAreaScale, 0.0, 0.94);
        }
        else
        {
            if (MusicNowPlaying.Visibility == Visibility.Visible)
            {
                AddZoomFade(MusicNowPlaying, MusicNowPlayingTransform, 1.0, 1.0);
                VideoArea.Opacity = 1.0;
                VideoAreaScale.ScaleX = 1.0;
                VideoAreaScale.ScaleY = 1.0;
            }
            if (VideoArea.Visibility == Visibility.Visible)
            {
                AddZoomFade(VideoArea, VideoAreaScale, 1.0, 1.0);
                MusicNowPlaying.Opacity = 1.0;
                MusicNowPlayingTransform.ScaleX = 1.0;
                MusicNowPlayingTransform.ScaleY = 1.0;
            }
        }

        sb.Begin();
    }

    private void UpdateMusicNowPlayingShift()
    {
        if (ViewModel.ArtworkVisibility != Visibility.Visible)
        {
            ToolTipService.SetToolTip(MusicArtworkFrame, null);
            if (Math.Abs(lastMusicShiftX) > 0.5)
            {
                lastMusicShiftX = 0;
                HoverAnimation.AnimateX(MusicNowPlaying, 0, 220);
            }
            return;
        }

        var columnWidth = WindowLayout.ColumnDefinitions[0].ActualWidth;
        if (columnWidth <= 0) columnWidth = Root.ActualWidth > 0 ? Root.ActualWidth : (WindowLayout.ActualWidth > 0 ? WindowLayout.ActualWidth : 1000);
        var winH = WindowLayout.ActualHeight > 0 ? WindowLayout.ActualHeight : 700;
        var musicMargin = hasAppliedMetrics ? pageMetrics.MusicMargin : 24;
        var leftAreaWidth = Math.Max(0, columnWidth - musicMargin * 2);
        var controlsH = ControlsSurface.Visibility == Visibility.Visible
            ? (ControlsSurface.ActualHeight > 0 ? ControlsSurface.ActualHeight : 116)
            : 24;
        var availableH = Math.Max(96, winH - controlsH - 64);

        MusicInfoPanel.Visibility = Visibility.Visible;
        MusicInfoPanel.MaxWidth = leftAreaWidth;
        MusicInfoPanel.Measure(new Windows.Foundation.Size(double.PositiveInfinity, availableH));
        var naturalInfoWidth = MusicInfoPanel.DesiredSize.Width;
        MusicInfoPanel.MaxWidth = leftAreaWidth;
        MusicInfoPanel.Measure(new Windows.Foundation.Size(leftAreaWidth, availableH));
        var stackedInfoHeight = MusicInfoPanel.DesiredSize.Height;

        var layout = MusicNowPlayingLayout.Calculate(leftAreaWidth, availableH, naturalInfoWidth, stackedInfoHeight);
        ApplyMusicNowPlayingLayout(layout);

        const double targetX = 0;
        if (Math.Abs(targetX - lastMusicShiftX) > 0.5)
        {
            lastMusicShiftX = targetX;
            HoverAnimation.AnimateX(MusicNowPlaying, targetX, 260);
        }
    }

    private void ApplyMusicNowPlayingLayout(MusicNowPlayingLayoutResult layout)
    {
        SetSquareSize(MusicArtworkFrame, layout.ArtworkSize);
        SetSquareSize(MusicArtwork, layout.ArtworkSize);
        MusicNowPlaying.ColumnSpacing = layout.ColumnSpacing;
        MusicNowPlaying.RowSpacing = layout.RowSpacing;
        MusicInfoPanel.MaxWidth = layout.InfoMaxWidth;

        var alignment = layout.Placement == MusicInfoPlacement.Beside ? TextAlignment.Left : TextAlignment.Center;
        TrackTitle.TextAlignment = alignment;
        TrackAlbum.TextAlignment = alignment;
        TrackArtist.TextAlignment = alignment;

        switch (layout.Placement)
        {
            case MusicInfoPlacement.Beside:
                Grid.SetRow(MusicInfoPanel, 0);
                Grid.SetColumn(MusicInfoPanel, 1);
                MusicInfoPanel.Visibility = Visibility.Visible;
                MusicInfoPanel.HorizontalAlignment = HorizontalAlignment.Left;
                break;
            case MusicInfoPlacement.Below:
                Grid.SetRow(MusicInfoPanel, 1);
                Grid.SetColumn(MusicInfoPanel, 0);
                MusicInfoPanel.Visibility = Visibility.Visible;
                MusicInfoPanel.HorizontalAlignment = HorizontalAlignment.Center;
                break;
            default:
                MusicInfoPanel.Visibility = Visibility.Collapsed;
                break;
        }
        ToolTipService.SetToolTip(MusicArtworkFrame, layout.Placement == MusicInfoPlacement.ArtworkOnly ? TrackTooltip() : null);
    }

    private string? TrackTooltip()
    {
        var props = ViewModel.Properties;
        if (props == null) return null;
        var tip = string.Join("\n", new[] { props.Title, props.Album, props.Artist }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrWhiteSpace(tip) ? null : tip;
    }

    private void OnLyricsRequested(object? sender, EventArgs e)
    {
        if (!ViewModel.IsMusic) return;
        if (!ViewModel.ShowLyrics) HideSettingsPanel();
        ViewModel.ToggleSidebarCommand.Execute(null);
    }

    // Runs a sidebar or options action requested from the content hub, after now playing is shown.
    internal void OpenFromHub(HubPlayerAction action)
    {
        switch (action)
        {
            case HubPlayerAction.Settings: OpenSettingsSidebar(); break;
            case HubPlayerAction.Lyrics: OnLyricsRequested(this, EventArgs.Empty); break;
            case HubPlayerAction.Queue: ViewModel.ToggleQueueCommand.Execute(null); break;
        }
    }

    internal bool ShowSettingsPanel { get; private set; }

    internal void OpenSettingsSidebar()
    {
        if (ShowSettingsPanel) return;
        ShowSettingsPanelExclusive();
    }

    private void ToggleSettingsPanelFromMenu()
    {
        if (ShowSettingsPanel) HideSettingsPanel();
        else ShowSettingsPanelExclusive();
    }

    private void OnExtensionsReloaded() => DispatcherQueue.TryEnqueue(menus.RebuildExtensionItems);

    // Opens a bar control's flyout when its control is dropped into the options menu.
    private void ShowBarFlyoutFromMenu(TransportControl control)
    {
        if (control == TransportControl.Volume) Transport.ShowVolumeFlyout();
        else if (control == TransportControl.Chapters) Transport.ShowChaptersFlyout();
        else if (control == TransportControl.Fit) Transport.ShowVideoFitMenu(menus.Aspect);
        else if (control == TransportControl.Tracks) menus.Subtitles.ShowAt(Transport.TracksAnchor);
    }

    private void OnSettingsPanelRequested(object? sender, EventArgs e)
    {
        if (ShowSettingsPanel) { HideSettingsPanel(); return; }
        ShowSettingsPanelExclusive();
    }

    // Queue and lyrics share the sidebar with settings, so close them first.
    private void ShowSettingsPanelExclusive()
    {
        if (ViewModel.ShowQueue) ViewModel.ToggleQueueCommand.Execute(null);
        if (ViewModel.ShowLyrics) ViewModel.ToggleSidebarCommand.Execute(null);
        ShowSettingsPanelContent();
    }

    private void ShowSettingsPanelContent()
    {
        ShowSettingsPanel = true;
        var panel = EnsureSettingsPanel();
        if (settingsPanelView is null)
        {
            settingsPanelView = new SettingsView(ViewModel, _ => OnAppThemeChanged(ElementTheme.Default), compactSidebar: true, showTitle: false);
            panel.Children.Add(settingsPanelView);
            SidebarHoverHeader.Attach(panel, settingsPanelView, Strings.Get("Settings_Title.Text"), HideSettingsPanel);
        }
        ShowSidebarPage(panel);
        Transport.SetSettingsChecked(true);
    }

    private void HideSettingsPanel()
    {
        if (!ShowSettingsPanel) return;
        ShowSettingsPanel = false;
        Transport.SetSettingsChecked(false);
        if (SettingsPanel is not null) HideSidebarPage(SettingsPanel);
    }

    internal bool ShowVideoPanel { get; private set; }

    // Video enhancements share the sidebar, so the queue, lyrics and settings pages close first.
    internal void ToggleVideoPanel()
    {
        if (ShowVideoPanel) { HideVideoPanel(); return; }
        if (ViewModel.ShowQueue) ViewModel.ToggleQueueCommand.Execute(null);
        if (ViewModel.ShowLyrics) ViewModel.ToggleSidebarCommand.Execute(null);
        HideSettingsPanel();
        ShowVideoPanel = true;
        var panel = EnsureVideoPanel();
        if (panel.Children.Count == 0)
        {
            var content = VideoEnhancementsFlyout.CreateContent(ViewModel);
            panel.Children.Add(content);
            SidebarHoverHeader.Attach(panel, content, Strings.Get("Menu_Video_Settings.Text"), HideVideoPanel);
        }
        ShowSidebarPage(panel);
    }

    private void HideVideoPanel()
    {
        if (!ShowVideoPanel) return;
        ShowVideoPanel = false;
        if (VideoPanel is not null) HideSidebarPage(VideoPanel);
    }

    private SettingsView? settingsPanelView;

    private FrameworkElement? activeSidebarPage;

    // Only one page is shown at a time; the host slides in and out as a unit.
    private void ShowSidebarPage(FrameworkElement page)
    {
        if (activeSidebarPage != null && activeSidebarPage != page) activeSidebarPage.Visibility = Visibility.Collapsed;
        if (page == QueuePanel || page == LyricsPanel) HideSettingsPanel();
        if (page != VideoPanel && ShowVideoPanel) HideVideoPanel();
        activeSidebarPage = page;
        page.Visibility = Visibility.Visible;
        SidebarHost.Visibility = Visibility.Visible;
        // Extension content is measured while the panel was collapsed, so it must be measured again now it is shown.
        if (page == LyricsPanel) foreach (var child in LyricsPanel.Children) child.InvalidateMeasure();
        SidebarHost.Margin = PinnedLyricsMargin(ControlsRevealed);
        HoverAnimation.SlideInX(SidebarHost);
        AnimatePanelColumn(open: true);
        UpdateMusicNowPlayingShift();
    }

    private void HideSidebarPage(FrameworkElement page)
    {
        // Another page took over the host, so it must stay on screen. Sliding it out here would hide the new page.
        var wasActive = activeSidebarPage == page;
        if (wasActive) activeSidebarPage = null;
        page.Visibility = Visibility.Collapsed;
        if (!wasActive && activeSidebarPage != null) return;
        HoverAnimation.SlideOutX(SidebarHost, () => { if (activeSidebarPage == null) SidebarHost.Visibility = Visibility.Collapsed; });
        AnimatePanelColumn(open: ViewModel.ShowQueue && ViewModel.HasMedia || ViewModel.ShowLyrics && ViewModel.IsMusic);
        UpdateMusicNowPlayingShift();
    }

    private void AnimatePanelColumn(bool open)
    {
        if (open) sidebarColumn.Open();
        else sidebarColumn.Close();
    }

    private void CollapseClosedPanels()
    {
        if (!ViewModel.ShowLyrics && LyricsPanel is { Visibility: Visibility.Visible } lyrics) lyrics.Visibility = Visibility.Collapsed;
        if (!ViewModel.ShowQueue && QueuePanel is { Visibility: Visibility.Visible } queue) queue.Visibility = Visibility.Collapsed;
        if (!ShowSettingsPanel && !ShowVideoPanel && activeSidebarPage == null) SidebarHost.Visibility = Visibility.Collapsed;
    }

    // The title bar hides on idle, so the docked panels only need to follow their top offset.
    private void UpdateDockedPanelChrome(bool revealed) => sidebarColumn.UpdateChrome(PinnedLyricsMargin(revealed));

    // Mounts the element an extension attached to the sidebar slot. The panel stays empty until an extension provides one.
    private void OnSidebarElementChanged(UIElement? element)
    {
        if (element == null)
        {
            LyricsPanel?.Children.Clear();
            return;
        }
        var panel = EnsureLyricsPanel();
        panel.Children.Clear();
        panel.Children.Add(element);
        // The element can arrive after the panel is already open, so it must be measured against the visible panel.
        if (panel.Visibility == Visibility.Visible) element.InvalidateMeasure();
    }

    private Border EnsureCompactTrackCard()
    {
        if (CompactTrackCard is not null) return CompactTrackCard;
        var card = (Border)FindName(nameof(CompactTrackCard));
        UpdateVideoBounds();
        return card;
    }

    private Border EnsureSeekToolTip() => SeekToolTip ?? (Border)FindName(nameof(SeekToolTip));

    private Grid EnsureLyricsPanel()
    {
        if (LyricsPanel is not null) return LyricsPanel;
        var panel = (Grid)FindName(nameof(LyricsPanel));
        UpdatePanelBackgrounds();
        return panel;
    }

    private Grid EnsureSettingsPanel() => SettingsPanel ?? (Grid)FindName(nameof(SettingsPanel));

    private Grid EnsureVideoPanel() => VideoPanel ?? (Grid)FindName(nameof(VideoPanel));

    private Grid EnsureQueuePanel()
    {
        if (QueuePanel is not null) return QueuePanel;
        var panel = (Grid)FindName(nameof(QueuePanel));
        queueAnimator ??= new QueueListAnimator(QueueList, DispatcherQueue, () => ViewModel.PlayPauseGlyph);
        UpdatePanelBackgrounds();
        return panel;
    }

    private bool hostVisible = true;

    internal void SetHostVisible(bool visible)
    {
        if (hostVisible == visible) return;
        hostVisible = visible;
        SyncTimers();
        if (ViewModel.ShowLyrics && ViewModel.IsMusic)
            ViewModel.RaiseSidebarVisibility(visible);
        if (visible)
        {
            UpdatePanelBackgrounds();
            if (ViewModel.HasMedia) ViewModel.Refresh();
        }
    }

    private void SyncTimers()
    {
        var active = hostVisible && ViewModel.HasMedia;
        if (active && ViewModel.IsPlaying)
        {
            if (!timer.IsRunning) timer.Start();
        }
        else if (timer.IsRunning)
        {
            timer.Stop();
        }

        if (active)
        {
            if (!hoverTimer.IsRunning) hoverTimer.Start();
        }
        else if (hoverTimer.IsRunning)
        {
            hoverTimer.Stop();
        }
    }

    private static Thickness PinnedLyricsMargin(bool revealed) => new(0, revealed ? 48 : 24, 0, 0);

    public static Visibility ToVisibility(bool visible) => visible.ToVisibility();

    public void Dispose()
    {
        timer.Stop();
        hoverTimer.Stop();
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.ExtensionsReloaded -= ViewModel.SubscribeExtensionViews;
        ViewModel.ExtensionsReloaded -= OnExtensionsReloaded;
        StopWaveformAnimation();
        ViewModel.AdvancedConsoleRequested -= OnAdvancedConsoleRequested;
        ViewModel.PlaybackEnded -= OnPlaybackEnded;
        PlayerSettingsStore.Instance.AppThemeChanged -= OnAppThemeChanged;
        menus.Hide();
        advancedConsoleWindow?.Close();
        Transport.HideFlyouts();
        menus.Dispose();
        VideoView.Dispose();
    }
}
