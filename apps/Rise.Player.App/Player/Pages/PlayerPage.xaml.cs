using Rise.Library.Native;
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
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Windows.System;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

public sealed partial class PlayerPage : UserControl, IDisposable
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer timer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer hoverTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer overlayHideTimer;
    private readonly MediaSidebar sidebar;
    // The controls have no height while they are hidden, but the sidebar keeps clear of where they come back.
    private double controlsRoom = 116;
    private double lastMusicShiftY = double.NaN;
    private MediaProperties? lastTrackProps;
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
        menus = new PlayerMenus(viewModel, owner, ToggleVideoPanel, ToggleSettingsPanelFromMenu, ShowBarFlyoutFromMenu, ShowSettingsGroup);
        sidebar = new MediaSidebar(viewModel, menus, _ => OnAppThemeChanged(ElementTheme.Default), SidebarColumn, MoveContentAside)
        {
            PlaybackControls = ControlsSurface,
            ShowsSettingsWithoutMedia = true,
        };
        sidebar.SettingsShownChanged += Transport.SetSettingsChecked;
        sidebar.PinnedBackdropChanged += width => PinnedBackdropChanged?.Invoke(width);
        SidebarHost.Children.Add(sidebar);
        Transport.Menus = menus;
        Transport.SettingsRequested += OnSettingsPanelRequested;
        Transport.LyricsRequested += OnLyricsRequested;
        Transport.QueueRequested += (_, _) => ViewModel.ToggleQueueCommand.Execute(null);
        Transport.ShareRequested += (_, _) => _ = menus.ShareCurrent();
        Transport.OpenRequested += (_, _) => OpenFilesFlyout.ShowAt(Transport.OpenAnchor);
        Transport.VideoFitMenuRequested += (_, _) => Transport.ShowVideoFitMenu(menus.Aspect);
        ViewModel.AdvancedConsoleRequested += OnAdvancedConsoleRequested;
        ViewModel.VisualisationChanging += (_, _) => AnimateVisualiserTransition(fadeOut: true);
        ViewModel.VisualisationChanged += (_, _) => AnimateVisualiserTransition(fadeOut: false);
        ViewModel.PlaybackEnded += OnPlaybackEnded;
        UpdatePanelBackgrounds();
        LoadVisualiser();
        showsVisualiser = ViewModel.IsVisualising;
        ShowPanelMaterial();
        sidebar.Moved += FollowPanels;
        VideoArea.SizeChanged += (_, _) => FollowPanels();
        Loaded += (_, _) =>
        {
            RefreshTheme();
            UpdateControls();
            UpdateArtworkPlayStateAnimation(animate: false);
        };
        PlayerSettingsStore.Instance.WindowGlazeChanged += OnWindowGlazeChanged;
        PlayerSettingsStore.Instance.AppThemeChanged += OnAppThemeChanged;
        ApplyLook();
        Look.Current.PropertyChanged += OnLookChanged;
        WindowLayout.SizeChanged += (_, _) =>
        {
            ApplyResponsiveLayout();
            PlaceSidebar();
        };
        ControlsSurface.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Height <= 0) return;
            controlsRoom = e.NewSize.Height;
            PlaceSidebar();
        };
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
        ViewModel.ControlsVisibilityChanged += (_, _) => UpdateControls();
        MediaSpace.SizeChanged += (_, _) =>
        {
            UpdateVideoBounds();
            UpdateControls();
            UpdateMusicNowPlayingShift();
        };
        Root.SizeChanged += (_, _) => ApplyResponsiveLayout();
        Root.LayoutUpdated += (_, _) => UpdateVideoBounds();
        VideoView.AddHandler(UIElement.RightTappedEvent, new RightTappedEventHandler(OnVideoRightTapped), true);
        VideoView.AddHandler(UIElement.TappedEvent, new TappedEventHandler(OnVideoTapped), true);
        VideoView.AddHandler(UIElement.DoubleTappedEvent, new DoubleTappedEventHandler(OnVideoDoubleTapped), true);
        VideoView.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnVideoPointerMoved), true);
        WatchViewGestures();
        WindowLayout.PointerWheelChanged += OnPlayerPointerWheel;
        foreach (var flyout in menus.Flyouts) TrackFlyout(flyout);
        TrackFlyout(OpenFilesFlyout);
        sidebar.SetActive(isOnScreen);
        ApplyResponsiveLayout();
        UpdateControls();
        ShowArtworkTint();
    }

    public void AttachRenderer(MpvPlaybackService playback) => VideoView.Attach(playback);

    // It is only there once the visualiser has been on.
    private void LoadVisualiser()
    {
        if (!ViewModel.IsVisualising) return;
        if (!ViewModel.ShowsMedia && Visualiser is null) FindName(nameof(Visualiser));
        if (ViewModel.ShowsMedia && MediaVisualiser is null) FindName(nameof(MediaVisualiser));
    }

    // Acrylic sees pictures and videos, but not what the visualiser draws. Over that, the panels leave the blur to it.
    private void ShowPanelMaterial()
    {
        // What fades out can be another one than is chosen now.
        if (ViewModel.IsVisualising) hasMedia = ViewModel.ShowsMedia;
        sidebar.IsOverVisualiser = ViewModel.IsVisualising && !hasMedia;
        if (CompactTrackCard is null) return;
        cardOverVisualiser ??= CompactTrackCard.Background;
        // The card is dark in every theme.
        cardAcrylic ??= new AcrylicBrush
        {
            TintColor = Windows.UI.Color.FromArgb(255, 44, 44, 44),
            TintOpacity = 0.15,
            TintLuminosityOpacity = 0.8,
            FallbackColor = Windows.UI.Color.FromArgb(166, 44, 44, 44),
        };
        CompactTrackCard.Background = hasMedia ? cardAcrylic : cardOverVisualiser;
    }

    // Whether the visualiser on the page, or the last one on it, is one of pictures or videos.
    private bool hasMedia;
    private Brush? cardOverVisualiser;
    private AcrylicBrush? cardAcrylic;

    private void TrackFlyout(Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase flyout)
    {
        flyout.Opened += (_, _) => { openFlyouts++; RecordInteraction(); UpdateControls(); };
        flyout.Closed += (_, _) => { openFlyouts = Math.Max(0, openFlyouts - 1); RecordInteraction(); UpdateHover(); };
    }

    // The overlay replaces mpv's subtitle drawing, so every style option is applied here.
    internal void ApplySubtitleOverlayStyle(SubtitleStyle style)
    {
        SubtitleStyling.ApplyText(SubtitleOverlayText, SubtitleShadowText, SubtitleShadowOffset, style);
        SubtitleStyling.ApplyDropShadow(SubtitleOverlayText, style);
        SubtitleOverlayText.FontSize *= SubtitleScale;
        SubtitleShadowText.FontSize *= SubtitleScale;
        SecondarySubtitleOverlayText.FontSize = SubtitleOverlayText.FontSize;
        SecondarySubtitleOverlayText.FontFamily = SubtitleOverlayText.FontFamily;
        SecondarySubtitleOverlayText.Foreground = SubtitleOverlayText.Foreground;
        SubtitleOverlay.Padding = new Thickness(style.Padding);
        SubtitleOverlay.CornerRadius = new CornerRadius(style.CornerRadius);
        UpdateSubtitleOverlayMargin(style);
        SubtitleOverlay.Background = SubtitleStyling.BoxBackground(style);
    }

    private void UpdateSubtitleOverlayMargin(SubtitleStyle style)
    {
        var side = hasAppliedMetrics ? pageMetrics.SubtitleSideMargin : 24;
        SubtitleOverlay.Margin = new Thickness(side, 0, side, style.BottomMargin * SubtitleScale);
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

        UpdateSubtitleOverlayMargin(ViewModel?.CurrentSubtitleStyle ?? SubtitleStyle.Default);
        UpdateVideoBounds();
        UpdateMusicNowPlayingShift();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(PlayerViewModel.VisualiserMode) or nameof(PlayerViewModel.IsMusicMoving)
            or nameof(PlayerViewModel.Visualisation) or nameof(PlayerViewModel.SongCanvas)) PrepareModeChange();
        if (args.PropertyName == nameof(PlayerViewModel.VideoAspect)) UpdateControls();
        if (args.PropertyName == nameof(PlayerViewModel.IsSkipIntroOffered)) OfferSkipIntro(ViewModel.IsSkipIntroOffered);
        if (args.PropertyName == nameof(PlayerViewModel.Preview)) ForgetPreview();
        if (args.PropertyName == nameof(PlayerViewModel.IsSphericalVideo)) ShowHand();
        if (args.PropertyName == nameof(PlayerViewModel.VideoPoster)) ShowVideoPoster();
        if (args.PropertyName == nameof(PlayerViewModel.ArtworkColour)) ShowArtworkTint();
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
            PlaceSidebar();
        }
        if (args.PropertyName is nameof(PlayerViewModel.VisualiserVisibility) or nameof(PlayerViewModel.MediaVisualiserVisibility))
        {
            LoadVisualiser();
            ShowPanelMaterial();
            FollowPanels();
        }
        if (args.PropertyName is nameof(PlayerViewModel.IsImmersive) or nameof(PlayerViewModel.IsVisualising))
        {
            keyboardControls = false;
            touchControls = false;
            SyncTimers();
            UpdateRootTheme();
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
        // The last to be told of when the visualiser is turned on or off.
        if (args.PropertyName == nameof(PlayerViewModel.IsImmersive)) ChangeMode();
        if (args.PropertyName is nameof(PlayerViewModel.ShowQueue) or nameof(PlayerViewModel.ShowLyrics)) UpdateControls();
        if (args.PropertyName is nameof(PlayerViewModel.ShowQueue) or nameof(PlayerViewModel.ShowLyrics) or nameof(PlayerViewModel.IsMusic)
            or nameof(PlayerViewModel.SidebarElement)) ShowCompactPanel();
        if (args.PropertyName is nameof(PlayerViewModel.HasMedia) or nameof(PlayerViewModel.ShowProperties)
            or nameof(PlayerViewModel.ArtworkVisibility) or nameof(PlayerViewModel.Properties)
            or nameof(PlayerViewModel.VisualiserMode) or nameof(PlayerViewModel.IsVisualising)
            or nameof(PlayerViewModel.IsPlaying) or nameof(PlayerViewModel.PlayingOn))
        {
            if (args.PropertyName == nameof(PlayerViewModel.IsPlaying))
            {
                SyncTimers();
                UpdateArtworkPlayStateAnimation(animate: true);
            }
            RefreshChromeSoon();
            if (args.PropertyName == nameof(PlayerViewModel.Properties) && isOnScreen)
                AnimateTrackChange(ViewModel.Properties);
        }
        }

    // The thumbnail gives way once the video's own first picture is there, so nothing black shows in between.
    private async void ShowVideoPoster()
    {
        if (ViewModel.VideoPoster is { } poster)
        {
            VideoPosterImage.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(poster);
            VideoPosterImage.Visibility = Visibility.Visible;
            // The last video's picture may have another shape, and would show beside the thumbnail.
            VideoView.Opacity = 0;
            return;
        }
        if (VideoPosterImage.Visibility == Visibility.Collapsed) return;
        var shown = VideoView.ShownFrames;
        for (var i = 0; i < 40 && VideoView.ShownFrames == shown && isOnScreen; i++) await System.Threading.Tasks.Task.Delay(25);
        if (ViewModel.VideoPoster is not null) return;
        VideoView.Opacity = 1;
        VideoPosterImage.Visibility = Visibility.Collapsed;
        VideoPosterImage.Source = null;
    }

    private void RecordInteraction() => lastInteraction = System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>
    /// Takes the colours of the theme now showing. The window calls this: WinUI stops raising ActualThemeChanged on the
    /// elements of a page once it has been taken out of the window and put back, as this one is for now playing.
    /// </summary>
    internal void RefreshTheme()
    {
        ShowArtworkTint();
        Transport.RefreshTheme();
    }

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

    private void OnLookChanged(object? sender, PropertyChangedEventArgs e)
    {
        ApplyLook();
        ShowArtworkTint();
        UpdateMusicNowPlayingShift();
        UpdateArtworkPlayStateAnimation(animate: true);
    }

    private void ApplyLook()
    {
        MusicArtworkFrame.CornerRadius = MusicArtwork.CornerRadius = new CornerRadius(Look.Current.PlayingCorners);
        TrackArtist.Visibility = Look.Current.PlayingArtist.ToVisibility();
        TrackAlbum.Visibility = Look.Current.PlayingAlbum.ToVisibility();
    }

    // The colour of the cover, for the window behind it.
    private Windows.UI.Color? CoverTint =>
        Look.Current.PlayingTint ? ArtistArtColor.WindowTint(ViewModel.ArtworkColour, WindowLayout.ActualTheme) : null;

    private void OnWindowGlazeChanged() => DispatcherQueue.TryEnqueue(ShowArtworkTint);

    private Storyboard? artworkTintStoryboard;

    // Fades from the last song's colour to this one's, at the strength the user chose for the window's tint.
    private void ShowArtworkTint()
    {
        // The tint already fades with the visualiser.
        isTintDue = isModeChanging;
        if (isTintDue) return;
        var tint = CoverTint;
        var opacity = tint is null ? 0 : PlayerSettingsStore.Instance.WindowGlazeOpacity / 100.0;
        var brush = ArtworkTintLayer.Fill as SolidColorBrush;
        if (brush is null) ArtworkTintLayer.Fill = brush = new SolidColorBrush(tint ?? Microsoft.UI.Colors.Transparent);
        var fromColour = ArtworkTintLayer.Opacity > 0 ? brush.Color : tint ?? brush.Color;
        var fromOpacity = ArtworkTintLayer.Opacity;
        artworkTintStoryboard?.Stop();
        brush.Color = tint ?? brush.Color;
        UpdatePanelBackgrounds();
        ArtworkTintLayer.Opacity = opacity;

        var duration = new Duration(TimeSpan.FromMilliseconds(400));
        ColorAnimation FadeColour(DependencyObject target, string property, Windows.UI.Color from, Windows.UI.Color to)
        {
            var animation = new ColorAnimation { From = from, To = to, Duration = duration, EnableDependentAnimation = true, FillBehavior = FillBehavior.Stop };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            return animation;
        }
        var fade = new DoubleAnimation { From = fromOpacity, To = opacity, Duration = duration, FillBehavior = FillBehavior.Stop };
        Storyboard.SetTarget(fade, ArtworkTintLayer);
        Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));
        artworkTintStoryboard = new Storyboard { Children =
        {
            FadeColour(brush, nameof(SolidColorBrush.Color), fromColour, brush.Color),
            fade,
        } };
        artworkTintStoryboard.Play();
    }

    private void UpdateRootTheme() =>
        Root.RequestedTheme = ViewModel.Properties?.IsVideo == true || LooksDark ? ElementTheme.Dark : ElementTheme.Default;

    private void UpdateOmbreTheme()
    {
        var light = WindowLayout.ActualTheme == ElementTheme.Light && ViewModel.Properties?.IsVideo != true && !LooksDark;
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
        var isAlbumArt = ViewModel.HasMedia && ViewModel.Properties?.IsVideo != true && !ViewModel.IsVisualising;
        VideoArea.Background = isAlbumArt && !isModeChanging ? null : new SolidColorBrush(Microsoft.UI.Colors.Black);

        // Only force a theme where the panel sits on a fixed dark surface; otherwise follow the app theme.
        var darkCards = ViewModel.Properties?.IsVideo == true || LooksDark;
        var cardTheme = darkCards ? ElementTheme.Dark : ElementTheme.Default;

        sidebar.RequestedTheme = cardTheme;
        var sidebarTint = Look.Current.SidebarTint ? ArtistArtColor.WindowTint(ViewModel.ArtworkColour, darkCards ? ElementTheme.Dark : WindowLayout.ActualTheme) : null;
        var sidebarTintOpacity = PlayerSettingsStore.Instance.WindowGlazeOpacity / 100.0;
        sidebar.SetTint(sidebarTint, sidebarTintOpacity);
        // The panel of the compact overlay lies under a video and not over it, so it keeps the theme of the app.
        var panelTint = Look.Current.PopOutTint ? ArtistArtColor.WindowTint(ViewModel.ArtworkColour, WindowLayout.ActualTheme) : null;
        CompactPanelTint.Fill = panelTint is { } colour ? new SolidColorBrush(colour) : null;
        CompactPanelTint.Opacity = sidebarTintOpacity;
    }

    private void UpdateVideoBounds()
    {
        // This runs after every layout, so it does nothing at all while neither thing it places is showing.
        if (VideoArea.Visibility != Visibility.Visible && CompactTrackCard is not { Visibility: Visibility.Visible }) return;
        if (MediaSpace.XamlRoot is null || WindowLayout.XamlRoot is null) return;
        var margin = new Thickness(0);
        if (!ViewModel.IsImmersive && !isModeChanging)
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
        var cardMargin = hasAppliedMetrics ? pageMetrics.CardMargin : 24;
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
        var target = ControlsLiftOffsets.CompactCard(controlsShown, compactOverlay?.BottomHeight ?? ControlsHeight, compactOverlay is null ? ControlsLiftGap : 0);
        if (element.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            element.RenderTransform = transform;
        }
        if (Math.Abs(transform.Y - target) < 0.5) return;
        HoverAnimation.AnimateY(element, target);
    }

    private const double ControlsLiftGap = 12;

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
        var dismissSeconds = PlayerSettingsStore.Instance.ControlsDismissSeconds;
        var reveal = ControlsRevealPolicy.ShouldReveal(new ControlsRevealInput(
            HasMedia: ViewModel.HasMedia,
            IsPlaying: ViewModel.IsPlaying,
            ControlsShowWhenPaused: PlayerSettingsStore.Instance.ControlsShowWhenPaused,
            PointerInside: pointerInside,
            Leaving: !pointerInside && leftTimestamp != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(leftTimestamp) < ControlsRevealPolicy.LeaveGrace(dismissSeconds),
            Active: ControlsRevealPolicy.StaysFor(dismissSeconds) is not { } stay || System.Diagnostics.Stopwatch.GetElapsedTime(lastInteraction) < stay,
            KeyboardControls: keyboardControls,
            TouchControls: touchControls,
            KeyboardFocus: keyboardControls && FocusedElement() is Control { FocusState: FocusState.Keyboard },
            OpenFlyouts: openFlyouts,
            Scrubbing: SeekBar.IsScrubbing || compactOverlay?.IsScrubbing == true,
            ShowProperties: ViewModel.ShowProperties,
            IsBusy: ViewModel.IsBusy,
            HasError: ViewModel.Error.Length > 0));
        var visible = ViewModel.HasMedia && (reveal || compactOverlay is not null && PlayerSettingsStore.Instance.IsOn(Rise.Library.Native.SettingKey.PopOutKeepControls));
        LiftAboveControls(SubtitleOverlay, visible);
        LiftAboveControls(SkipIntroButton, visible);
        if (compactOverlay is not null)
        {
            compactOverlay.ShowControls(visible);
            SetControlsRevealed(reveal);
            return;
        }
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
            PlaceCompactCard(reveal, firstShow);
        }
        else
        {
            if (CompactTrackCard != null && !isModeChanging) CompactTrackCard.Visibility = Visibility.Collapsed;
            lastCompactTargetY = double.NaN;
        }
        if (ViewModel.ArtworkVisibility == Visibility.Visible)
        {
            var sliderHeight = SeekBar.ActualHeight > 0 ? SeekBar.ActualHeight : 32;
            var musicTargetY = ControlsLiftOffsets.MusicCard(reveal, sliderHeight);
            if (ControlsLiftOffsets.ShouldAnimate(musicTargetY, lastMusicShiftY))
            {
                // The cover is about to fly there, so its place does not move as well.
                var isArriving = isModeChanging && double.IsNaN(lastMusicShiftY);
                lastMusicShiftY = musicTargetY;
                if (isArriving) MusicNowPlayingTransform.TranslateY = musicTargetY;
                else HoverAnimation.AnimateY(MusicNowPlaying, musicTargetY, 220);
            }
        }
        else
        {
            lastMusicShiftY = double.NaN;
        }
        SetControlsRevealed(reveal);
    }

    /// <summary>Whether the window's title bar is out of the way, so that the sidebar can go up to the top.</summary>
    internal bool IsTitleBarHidden
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            StretchSidebar();
        }
    }

    private void StretchSidebar() => sidebar.Stretch(toTop: IsTitleBarHidden, toBottom: !ControlsRevealed);

    private void PlaceCompactCard()
    {
        if (ViewModel.IsVisualising && CompactTrackCard is { Visibility: Visibility.Visible }) PlaceCompactCard(ControlsRevealed, firstShow: false);
    }

    // Along with the sidebar, which ends at the same height.
    private void PlaceCompactCard(bool reveal, bool firstShow)
    {
        var targetY = reveal ? -ControlsReach : 0;
        if (!firstShow && !ControlsLiftOffsets.ShouldAnimate(targetY, lastCompactTargetY)) return;
        cardLift = (firstShow && isModeChanging ? targetY : CardLiftNow, targetY, Stopwatch.GetTimestamp());
        FollowPanels();
        lastCompactTargetY = targetY;
        // The cover is about to fly there, so it is there already.
        if (firstShow && isModeChanging) CompactTrackCard.RenderTransform = new TranslateTransform { Y = targetY };
        else HoverAnimation.AnimateY(CompactTrackCard, targetY, MediaSidebar.StretchMilliseconds);
    }

    private void SetControlsRevealed(bool reveal)
    {
        if (ControlsRevealed == reveal) return;
        ControlsRevealed = reveal;
        // The window hides or shows its title bar here.
        ControlsRevealedChanged?.Invoke(this, EventArgs.Empty);
        StretchSidebar();
    }

    /// <summary>Does what the user gave a pressed key to do. The window passes on every key that nothing else took.</summary>
    internal void HandleKeyDown(KeyRoutedEventArgs args)
    {
        var focused = FocusedElement();
        // A function key types nothing, so it still works in a text box.
        if (focused is TextBox or PasswordBox or RichEditBox && args.Key is < VirtualKey.F1 or > VirtualKey.F24) return;
        var shortcut = ShortcutStore.Pressed(args.Key);
        if (ViewModel.HasMedia)
        {
            if (!ShortcutKeys.IsDown(VirtualKey.Menu) &&
                ExtensionMenuRegistry.FindShortcut(args.Key, ShortcutKeys.IsDown(VirtualKey.Control), ShortcutKeys.IsDown(VirtualKey.Shift)) is { } extension)
            {
                _ = extension.Host.Request(extension.Item.Command);
                args.Handled = true;
                return;
            }
            // The controls come up for what shows on them.
            if (shortcut is null or { Group: "playback" or "sound" })
            {
                keyboardControls = true;
                RecordInteraction();
                UpdateControls();
            }
            if (args.Key == VirtualKey.Tab && focused is not Control)
            {
                if (compactOverlay is not null) compactOverlay.FocusPlayPause();
                else Transport.FocusPlayPause();
                args.Handled = true;
                return;
            }
        }
        if (shortcut is null || !HasRoomFor(shortcut) || focused is Slider && MovesSlider(args.Key)) return;
        args.Handled = RunShortcut(shortcut.Id);
    }

    private static bool MovesSlider(VirtualKey key) => key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down
        or VirtualKey.Home or VirtualKey.End or VirtualKey.PageUp or VirtualKey.PageDown;

    private bool RunShortcut(string id)
    {
        switch (id)
        {
            case "playPause" when ViewModel.HasMedia:
                TogglePlayPauseWithOverlay();
                return true;
            case "cast" when ViewModel.CanCast:
                Controls.AudioPanel.ShowCasting(compactOverlay?.MenuAnchor ?? Transport.OptionsAnchor, ViewModel);
                return true;
        }
        if (!ViewModel.RunShortcut(id)) return false;
        if (id == "skipBack") ShowTransportOverlay(SeekBackOverlay);
        else if (id == "skipForward") ShowTransportOverlay(SeekForwardOverlay);
        return true;
    }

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

        try { await dialog.ShowInAppThemeAsync(); }
        finally { timer.Stop(); }

        if (!string.IsNullOrEmpty(detectedDrive))
        {
            if (dvd) await ViewModel.PlayDiscDriveAsync(true, detectedDrive);
            else await ViewModel.ShowAudioCdAsync(detectedDrive);
        }
    }

    private void OnOpenFlyoutItemClick(object sender, RoutedEventArgs args) => OpenFilesFlyout.Hide();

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

    private void OfferSkipIntro(bool isOffered)
    {
        SkipIntroFade.Opacity = isOffered ? 1 : 0;
        SkipIntroFade.IsHitTestVisible = SkipIntroButton.IsTabStop = isOffered;
    }

    private void OnSkipIntroClick(object sender, RoutedEventArgs args) => ViewModel.SkipIntro();

    private void OnVideoTapped(object sender, TappedRoutedEventArgs args)
    {
        if (!ViewModel.HasMedia || args.OriginalSource is TextBox) return;
        if (ViewModel.IsDiscMenuOpen)
        {
            PointInDiscMenu(args.GetPosition(VideoView), click: true);
            args.Handled = true;
            return;
        }
        // Letting go of a 360° video is not a click.
        if (hasLookedAround || PlayerSettingsStore.Instance.Choice(SettingKey.PlayerVideoClick) == "Nothing") return;
        TogglePlayPauseWithOverlay();
        args.Handled = true;
    }

    private void PointInDiscMenu(Windows.Foundation.Point at, bool click)
    {
        if (VideoView.ActualWidth > 0 && VideoView.ActualHeight > 0)
            ViewModel.PointInDiscMenu(at.X / VideoView.ActualWidth, at.Y / VideoView.ActualHeight, click);
    }

    // The button under the pointer lights up in a disc's menu.
    private void OnVideoPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (ViewModel.IsDiscMenuOpen) PointInDiscMenu(args.GetCurrentPoint(VideoView).Position, click: false);
    }

    /// <summary>Takes the keys of a disc's menu while it is on screen. True when it took this one.</summary>
    internal bool HandleDiscMenuKey(VirtualKey key, DependencyObject behind)
    {
        if (!ViewModel.IsDiscMenuOpen) return false;
        // Someone who moved to a button or slider with the keyboard means that one. The page behind the
        // player can keep the focus while it is hidden, and that doesn't count.
        var focused = FocusedElement();
        if (focused is TextBox or MenuFlyoutItemBase or Control { FocusState: FocusState.Keyboard } &&
            !IsWithin(focused as DependencyObject, behind)) return false;
        var press = key switch
        {
            VirtualKey.Up => "up",
            VirtualKey.Down => "down",
            VirtualKey.Left => "left",
            VirtualKey.Right => "right",
            VirtualKey.Enter => "select",
            VirtualKey.Back => "prev",
            _ => null,
        };
        if (press is null) return false;
        ViewModel.PressInDiscMenu(press);
        return true;
    }

    private void OnVideoDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (!ViewModel.HasMedia || args.OriginalSource is TextBox || ViewModel.IsDiscMenuOpen) return;
        var action = PlayerSettingsStore.Instance.Choice(SettingKey.PlayerVideoDoubleClick);
        args.Handled = true;
        if (action == "Nothing") return;
        if (action == "FullScreen")
        {
            // The first of the two clicks has already paused or played it.
            if (PlayerSettingsStore.Instance.Choice(SettingKey.PlayerVideoClick) == "PlayPause") ViewModel.TogglePauseCommand.Execute(null);
            HideTransportOverlays();
            ViewModel.ToggleFullScreenCommand.Execute(null);
            return;
        }
        var x = args.GetPosition(VideoView).X;
        var isLeft = x < VideoView.ActualWidth / 2;
        if (isLeft) ViewModel.SeekBackCommand.Execute(null);
        else ViewModel.SeekForwardCommand.Execute(null);
        ShowTransportOverlay(isLeft ? SeekBackOverlay : SeekForwardOverlay);
    }

    // The queue, lyrics and settings scroll with the wheel, so it only counts over the player itself.
    private void OnPlayerPointerWheel(object sender, PointerRoutedEventArgs args)
    {
        if (!ViewModel.HasMedia || IsWithin(args.OriginalSource as DependencyObject, SidebarHost)) return;
        var isUp = args.GetCurrentPoint(WindowLayout).Properties.MouseWheelDelta > 0;
        switch (PlayerSettingsStore.Instance.Choice(SettingKey.PlayerWheel))
        {
            case "Volume":
                ViewModel.RunShortcut(isUp ? "volumeUp" : "volumeDown");
                break;
            case "Skip":
                if (isUp) ViewModel.SeekForwardCommand.Execute(null);
                else ViewModel.SeekBackCommand.Execute(null);
                ShowTransportOverlay(isUp ? SeekForwardOverlay : SeekBackOverlay);
                break;
            default:
                return;
        }
        args.Handled = true;
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject part)
    {
        while (element is not null && element != part) element = VisualTreeHelper.GetParent(element);
        return element is not null;
    }

    private void TogglePlayPauseWithOverlay()
    {
        ViewModel.TogglePauseCommand.Execute(null);
        PlayPauseOverlayGlyph.Glyph = ViewModel.PlayPauseGlyph;
        ShowTransportOverlay(PlayPauseOverlay);
    }

    private readonly Dictionary<UIElement, Microsoft.UI.Xaml.Media.Animation.Storyboard> overlayAnimations = new();
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? artworkScaleStoryboard;

    private double RestingArtworkScale => ViewModel.IsPlaying || !Look.Current.ShrinkWhenPaused ? 1.0 : 0.85;

    private void UpdateArtworkPlayStateAnimation(bool animate)
    {
        var target = RestingArtworkScale;
        MusicArtworkFrame.Translation = ViewModel.IsPlaying
            ? new System.Numerics.Vector3(0, 0, 32)
            : System.Numerics.Vector3.Zero;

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
        sb.Play();
    }

    // Shows one transport overlay with a zoom-in animation and restarts the auto-hide timer.
    private void ShowTransportOverlay(UIElement overlay)
    {
        // They would cover the buttons of a compact overlay.
        if (!Look.Current.ActionSymbols || compactOverlay is not null) return;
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
        sb.Play();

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
            sb.Play();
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

        var targetScale = RestingArtworkScale;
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
        AddOverlayAnimation(sb, MusicGlow, nameof(UIElement.Opacity), 0, 1, artDuration, ease);
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleX), 0.88, targetScale, artDuration, ease);
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleY), 0.88, targetScale, artDuration, ease);

        AddOverlayAnimation(sb, MusicInfoPanel, nameof(UIElement.Opacity), 0, 1, infoDuration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.TranslateY), 16, 0, infoDuration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.ScaleX), 0.96, 1, infoDuration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.ScaleY), 0.96, 1, infoDuration, ease);

        MusicArtworkFrame.Opacity = 1;
        MusicGlow.Opacity = 1;
        MusicArtworkScale.ScaleX = targetScale;
        MusicArtworkScale.ScaleY = targetScale;
        MusicInfoPanel.Opacity = 1;
        MusicInfoTransform.TranslateY = 0;
        MusicInfoTransform.ScaleX = 1;
        MusicInfoTransform.ScaleY = 1;

        centerTransitionStoryboard = sb;
        sb.Completed += (_, _) => { if (centerTransitionStoryboard == sb) centerTransitionStoryboard = null; };
        sb.Play();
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
        AddOverlayAnimation(sb, MusicGlow, nameof(UIElement.Opacity), MusicGlow.Opacity, 0, duration, ease);
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleX), MusicArtworkScale.ScaleX, 0.88, duration, ease);
        AddOverlayAnimation(sb, MusicArtworkScale, nameof(CompositeTransform.ScaleY), MusicArtworkScale.ScaleY, 0.88, duration, ease);

        AddOverlayAnimation(sb, MusicInfoPanel, nameof(UIElement.Opacity), MusicInfoPanel.Opacity, 0, duration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.TranslateY), MusicInfoTransform.TranslateY, 14, duration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.ScaleX), MusicInfoTransform.ScaleX, 0.96, duration, ease);
        AddOverlayAnimation(sb, MusicInfoTransform, nameof(CompositeTransform.ScaleY), MusicInfoTransform.ScaleY, 0.96, duration, ease);

        MusicArtworkFrame.Opacity = 0;
        MusicGlow.Opacity = 0;
        MusicInfoPanel.Opacity = 0;

        centerTransitionStoryboard = sb;
        sb.Completed += (_, _) => { if (centerTransitionStoryboard == sb) centerTransitionStoryboard = null; };
        sb.Play();
    }

    internal void ResetCenterVisual()
    {
        centerTransitionStoryboard?.Stop();
        centerTransitionStoryboard = null;
        MusicArtworkFrame.Opacity = 1;
        MusicGlow.Opacity = 1;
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
        SeekToolTipChapter.Text = PlaybackTiming.ChapterAt(ViewModel.Chapters, milliseconds)?.Title ?? "";
        SeekToolTipChapter.Visibility = (SeekToolTipChapter.Text.Length > 0).ToVisibility();
        ShowPreview(milliseconds);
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

        sb.Play();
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

        sb.Play();
    }

    private void UpdateMusicNowPlayingShift()
    {
        if (ViewModel.ArtworkVisibility != Visibility.Visible)
        {
            ToolTipService.SetToolTip(MusicArtworkFrame, null);
            return;
        }

        // Worked out rather than read, because the sidebar may have only just taken its room.
        var columnWidth = WindowLayout.ActualWidth - sidebar.ReservedWidth;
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

        var layout = MusicNowPlayingLayout.Calculate(leftAreaWidth, availableH, naturalInfoWidth, stackedInfoHeight,
            Look.Current.PlayingCoverScale, Look.Current.PlayingDetails);
        ApplyMusicNowPlayingLayout(layout);
    }

    private void ApplyMusicNowPlayingLayout(MusicNowPlayingLayoutResult layout)
    {
        SetSquareSize(MusicArtworkFrame, layout.ArtworkSize);
        MusicGlow.ArtSize = layout.ArtworkSize;
        SetSquareSize(MusicArtwork, layout.ArtworkSize);
        MusicNowPlaying.ColumnSpacing = layout.ColumnSpacing;
        MusicNowPlaying.RowSpacing = layout.RowSpacing;
        MusicInfoPanel.MaxWidth = layout.InfoMaxWidth;

        var alignment = layout.Placement == MusicInfoPlacement.Beside ? TextAlignment.Left : TextAlignment.Center;
        TrackTitle.TextAlignment = alignment;
        TrackAlbum.TextAlignment = alignment;
        TrackArtist.TextAlignment = alignment;
        PlayingOnLine.HorizontalAlignment = layout.Placement == MusicInfoPlacement.Beside ? HorizontalAlignment.Left : HorizontalAlignment.Center;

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
        ViewModel.ToggleSidebarCommand.Execute(null);
    }

    // False while the content hub is on screen, which then shows the queue, lyrics and settings in its own sidebar.
    private bool isOnScreen = true;
    private bool chromeRefreshQueued;

    /// <summary>Raised by the menus the player shares with the hub's media bar when the hub should open the panel.</summary>
    internal event Action<HubPlayerAction>? HubPanelRequested;

    /// <summary>Raised with the width pinned lyrics give their own background, or 0.</summary>
    internal event Action<double>? PinnedBackdropChanged;

    internal void SetOnScreen(bool onScreen)
    {
        if (isOnScreen == onScreen) return;
        isOnScreen = onScreen;
        FinishModeChange();
        sidebar.SetActive(onScreen && compactOverlay is null);
        SyncTimers();
        if (!onScreen) return;
        if (ViewModel.HasMedia) UpdateHover();
        RefreshChromeSoon();
    }

    // A new song changes half a dozen things at once, and each used to lay the page out again. Now they are all
    // answered together, and not at all while the page is behind the hub.
    private void RefreshChromeSoon()
    {
        if (chromeRefreshQueued || !isOnScreen) return;
        chromeRefreshQueued = DispatcherQueue.TryEnqueue(() =>
        {
            chromeRefreshQueued = false;
            UpdateControls();
            UpdatePanelBackgrounds();
            UpdateMusicNowPlayingShift();
        });
    }

    internal void OpenSettingsSidebar() => sidebar.ShowSettings();

    /// <summary>Opens the settings panel at the lyrics options.</summary>
    internal void OpenLyricsSettings() => sidebar.ShowLyricsSettings();

    // The menus are shared with the hub's media bar, so these open the sidebar of whichever page is on screen.
    private void ToggleSettingsPanelFromMenu() => TogglePanel(HubPlayerAction.Settings);

    // From the menu it was asked for in, as this page may not be on screen.
    private void ShowSettingsGroup(SettingsGroup group, XamlRoot? root)
    {
        if ((root ?? XamlRoot) is { } place) _ = SettingsView.OpenAloneAsync(group, place, ViewModel);
    }

    internal void ToggleVideoPanel() => TogglePanel(HubPlayerAction.Video);

    private void TogglePanel(HubPlayerAction page)
    {
        if (compactOverlay is not null)
        {
            // These need the full window, and open once the page has its size back.
            ViewModel.ToggleCompactOverlayCommand.Execute(null);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => sidebar.Toggle(page));
        }
        else if (isOnScreen) sidebar.Toggle(page);
        else HubPanelRequested?.Invoke(page);
    }

    private void OnExtensionsReloaded() => DispatcherQueue.TryEnqueue(menus.RebuildExtensionItems);

    // Opens a bar control's flyout when its control is dropped into the options menu.
    private void ShowBarFlyoutFromMenu(TransportControl control)
    {
        // The bar is not there in a compact overlay, so they open at the button of the menu.
        var anchor = compactOverlay?.MenuAnchor;
        if (control == TransportControl.Volume) Transport.ShowAudioFlyout(anchor);
        else if (control == TransportControl.Chapters) Transport.ShowChaptersFlyout(anchor);
        else if (control == TransportControl.Fit) Transport.ShowVideoFitMenu(menus.Aspect);
        else if (control == TransportControl.Tracks) menus.Subtitles.ShowAt(anchor ?? Transport.TracksAnchor);
    }

    private void OnSettingsPanelRequested(object? sender, EventArgs e) => sidebar.Toggle(HubPlayerAction.Settings);

    private void PlaceSidebar()
    {
        // The controls run the whole width of the page, so there is never room beside them. Their padding is empty.
        sidebar.Place(WindowLayout.ActualWidth, ControlsReach, besideBar: 0);
        PlaceCompactCard();
    }

    // How far the controls reach up from the bottom of the window, also while they are hidden.
    private double ControlsReach => ViewModel.HasMedia ? controlsRoom - ControlsSurface.Padding.Top + Root.Padding.Bottom : 0;

    // The content already has its new size and place. These start it from where it was, so it is seen to move over for
    // the sidebar and back again.
    private List<SettleAnimation.Track> MoveContentAside(double lost)
    {
        var motion = sidebar.Motion;
        var tracks = new List<SettleAnimation.Track>();
        var width = WindowLayout.ActualWidth - sidebar.ReservedWidth;
        if (Math.Abs(lost) < 0.5 || width <= 0) return tracks;

        void Scale(CompositeTransform transform, double ratio)
        {
            foreach (var axis in new[] { nameof(CompositeTransform.ScaleX), nameof(CompositeTransform.ScaleY) })
                tracks.Add(new(transform, axis, motion.Current(transform, axis, 1) * ratio, 1));
        }

        if (ViewModel.ArtworkVisibility == Visibility.Visible)
        {
            var artBefore = MusicArtworkFrame.Width;
            UpdateMusicNowPlayingShift();
            tracks.Add(motion.ShiftX(MusicNowPlaying, lost / 2));
            if (artBefore > 0 && MusicArtworkFrame.Width > 0) Scale(MusicNowPlayingTransform, artBefore / MusicArtworkFrame.Width);
        }
        if (VideoArea.Visibility == Visibility.Visible && !ViewModel.IsImmersive)
        {
            tracks.Add(motion.ShiftX(VideoArea, lost / 2));
            Scale(VideoAreaScale, (width + lost) / width);
        }
        if (ControlsSurface.Visibility == Visibility.Visible)
        {
            if (SeekBar.RenderTransform is not CompositeTransform seek) SeekBar.RenderTransform = seek = new CompositeTransform();
            if (SeekBar.ActualWidth - lost > 0)
                tracks.Add(new(seek, nameof(CompositeTransform.ScaleX), motion.Current(seek, nameof(CompositeTransform.ScaleX), 1) * SeekBar.ActualWidth / (SeekBar.ActualWidth - lost), 1));
            tracks.Add(motion.ShiftX(SeekTotalTime, lost));
            tracks.Add(motion.ShiftX(Transport.CentreButtons, lost / 2));
            tracks.Add(motion.ShiftX(Transport.RightButtons, lost));
        }
        if (SubtitleOverlay.Visibility == Visibility.Visible) tracks.Add(motion.ShiftX(SubtitleOverlay, lost / 2));
        if (SkipIntroButton.Visibility == Visibility.Visible) tracks.Add(motion.ShiftX(SkipIntroButton, lost));
        return tracks;
    }

    private Border EnsureCompactTrackCard()
    {
        if (CompactTrackCard is not null) return CompactTrackCard;
        var card = (Border)FindName(nameof(CompactTrackCard));
        if (hasAppliedMetrics) card.Margin = new Thickness(pageMetrics.CardMargin);
        card.SizeChanged += (_, _) => FollowPanels();
        ShowPanelMaterial();
        UpdateVideoBounds();
        return card;
    }

    private Border EnsureSeekToolTip() => SeekToolTip ?? (Border)FindName(nameof(SeekToolTip));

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

        // Behind the hub there are no controls to show or hide.
        if (active && isOnScreen)
        {
            if (!hoverTimer.IsRunning) hoverTimer.Start();
        }
        else if (hoverTimer.IsRunning)
        {
            hoverTimer.Stop();
        }
    }

    public static Visibility ToVisibility(bool visible) => visible.ToVisibility();

    public static Visibility ToCollapsed(bool hidden) => (!hidden).ToVisibility();

    public static Visibility WhenNamed(string? name) => (!string.IsNullOrEmpty(name)).ToVisibility();

    // Takes the lyrics off the page, for when the window is about to close.
    internal void CloseSidebar() => sidebar.SetActive(false);

    public void Dispose()
    {
        timer.Stop();
        hoverTimer.Stop();
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ViewModel.ExtensionsReloaded -= ViewModel.SubscribeExtensionViews;
        ViewModel.ExtensionsReloaded -= OnExtensionsReloaded;
        sidebar.SetActive(false);
        ViewModel.AdvancedConsoleRequested -= OnAdvancedConsoleRequested;
        ViewModel.PlaybackEnded -= OnPlaybackEnded;
        PlayerSettingsStore.Instance.AppThemeChanged -= OnAppThemeChanged;
        PlayerSettingsStore.Instance.WindowGlazeChanged -= OnWindowGlazeChanged;
        Look.Current.PropertyChanged -= OnLookChanged;
        menus.Hide();
        advancedConsoleWindow?.Close();
        Transport.HideFlyouts();
        menus.Dispose();
        VideoView.Dispose();
        Visualiser?.Dispose();
    }
}
