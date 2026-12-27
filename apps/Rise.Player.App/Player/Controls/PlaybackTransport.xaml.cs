using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Services;
using Rise.App.Player.Helpers;

namespace Rise.App.Player.Controls;

// Shared transport row for the full player and the mini bar. Controls are built from the
// catalog and placed by the data-driven transport layout; no StackPanels are used.
public sealed partial class PlaybackTransport : UserControl
{
    private const int HoldDelayMs = 500;

    private readonly Dictionary<TransportControl, TransportControlSlot> slots = new();
    private readonly Dictionary<TransportControl, double> widths = new();
    private readonly Dictionary<TransportSection, TransportPanel> sections = new();
    private Button optionsButton = null!;
    private FontIcon optionsIcon = null!;
    private Button volumeButton = null!;
    private Button chaptersButton = null!;
    private Button playButton = null!;
    private ToggleButton videoFitButton = null!;
    private ToggleButton settingsButton = null!;
    private Button tracksButton = null!;
    private Button qualityButton = null!;
    private ScaleTransform playScale = null!;
    private Flyout volumeFlyout = null!;
    private Slider volumeSlider = null!;
    private TextBlock volumeValue = null!;
    private Button muteButton = null!;
    private FontIcon muteIcon = null!;
    private Flyout chaptersFlyout = null!;
    private ListView chaptersList = null!;
    private DispatcherQueueTimer? volumeHoldTimer;
    private bool volumeHoldTriggered;
    private bool holdGesturesAttached;
    private bool arranged;
    private TransportControl arrangedPinned;
    private bool syncingVolume;
    private PlayerMenus? menus;

    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel), typeof(PlayerViewModel), typeof(PlaybackTransport), new PropertyMetadata(null, OnViewModelChanged));

    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(TransportMode), typeof(PlaybackTransport), new PropertyMetadata(TransportMode.Full, OnModeChanged));

    public PlaybackTransport()
    {
        InitializeComponent();
        sections[TransportSection.Left] = LeftTransportSection;
        sections[TransportSection.Center] = CenterTransportSection;
        sections[TransportSection.Right] = RightTransportSection;
        BuildControls();
        BuildFlyouts();
        ApplyMetrics();
        TransportRow.SizeChanged += (_, _) => RefreshLayout(rearrange: false);
        TransportRow.Loaded += (_, _) => RefreshLayout(rearrange: true);
        volumeButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnVolumePointerPressed), true);
        volumeButton.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnVolumePointerStopped), true);
        volumeButton.PointerExited += (_, _) => volumeHoldTimer?.Stop();
        volumeButton.PointerCanceled += (_, _) => volumeHoldTimer?.Stop();
        volumeFlyout.Opening += OnVolumeFlyoutOpening;
        RefreshLayout(rearrange: true);
    }

    // Raised when a page-only action is requested. The page owns the handler, so the control stays free of page state.
    public event EventHandler? SettingsRequested;
    public event EventHandler? LyricsRequested;
    public event EventHandler? ShareRequested;
    public event EventHandler? CastRequested;
    public event EventHandler? OpenRequested;
    public event EventHandler? VideoFitMenuRequested;
    public event EventHandler? QueueRequested;

    public PlayerViewModel? ViewModel
    {
        get => (PlayerViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    // Menu flyouts owned by the host. The control anchors them to its buttons.
    internal PlayerMenus? Menus
    {
        get => menus;
        set
        {
            menus = value;
            optionsButton.Flyout = value?.Options;
            tracksButton.Flyout = value?.Subtitles;
            qualityButton.Flyout = value?.Quality;
            RefreshLayout(rearrange: false);
        }
    }

    private static void OnViewModelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (PlaybackTransport)sender;
        if (args.OldValue is PlayerViewModel oldModel)
        {
            oldModel.TransportLayoutChanged -= control.OnTransportLayoutChanged;
            oldModel.PropertyChanged -= control.OnViewModelPropertyChanged;
        }
        if (args.NewValue is PlayerViewModel newModel)
        {
            newModel.TransportLayoutChanged += control.OnTransportLayoutChanged;
            newModel.PropertyChanged += control.OnViewModelPropertyChanged;
            if (!control.holdGesturesAttached)
            {
                TransportHoldGesture.Attach(control.PreviousButtonForGesture, newModel, -1);
                TransportHoldGesture.Attach(control.NextButtonForGesture, newModel, 1);
                control.holdGesturesAttached = true;
            }
        }
        control.arranged = false;
        control.RefreshLayout(rearrange: true);
    }

    // Mini shows the same controls at about the size of normal buttons. Sizes are applied by ApplyMode.
    public TransportMode Mode
    {
        get => (TransportMode)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    private static void OnModeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (PlaybackTransport)sender;
        control.ApplyMetrics();
        control.RefreshLayout(rearrange: true);
    }

    private void OnTransportLayoutChanged(object? sender, EventArgs args)
    {
        arranged = false;
        RefreshLayout(rearrange: true);
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (ViewModel is null) return;
        if (args.PropertyName is nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.Duration)
            or nameof(PlayerViewModel.SubtitleText) or nameof(PlayerViewModel.SecondarySubtitleText)
            or nameof(PlayerViewModel.ChapterPositions) or nameof(PlayerViewModel.VideoAspect)
            or nameof(PlayerViewModel.LoadedFraction)
            or nameof(PlayerViewModel.SeekProgress) or nameof(PlayerViewModel.CurrentTimeText)
            or nameof(PlayerViewModel.TotalTimeText) or nameof(PlayerViewModel.RemainingTimeText)
            or nameof(PlayerViewModel.LeftTimeText) or nameof(PlayerViewModel.TrackArtistAlbum)
            or nameof(PlayerViewModel.TransportPreset))
            return;
        RefreshLayout(rearrange: false);
    }

    private void RefreshLayout(bool rearrange)
    {
        if (ViewModel is null)
        {
            foreach (var slot in slots.Values) slot.Element.Visibility = Visibility.Collapsed;
            optionsButton.Visibility = Visibility.Collapsed;
            return;
        }
        UpdateSlotStates(ViewModel);
        // A checked panel toggle (lyrics, queue, settings, full screen) stays on the bar so it can always be dismissed.
        var pinned = TransportControlCatalog.Pinned(slots.Values);
        if (rearrange || !arranged || pinned != arrangedPinned)
        {
            ArrangeItems(pinned);
            arranged = true;
            arrangedPinned = pinned;
        }
        UpdateWidths();
        var isVideo = ViewModel.Properties?.IsVideo == true;
        var timeOnSeekBar = ViewModel.TimeOnSeekBar && !ViewModel.IsCompactLayout;
        var controls = PlayerTransportLayout.Calculate(TransportRow.ActualWidth, widths, OuterWidth(optionsButton), isVideo,
            ViewModel.TransportLayout, timeOnSeekBar, ViewModel.ShuffleRepeatInQueue, pinned);
        var visible = PlayerTransportLayout.VisibleControls(controls, AllowedControls(isVideo), QueueHeaderControlSet());
        foreach (var (control, slot) in slots)
        {
            if (control == TransportControl.Play)
            {
                slot.Element.Visibility = Visibility.Visible;
                continue;
            }
            var show = (visible & control) != 0 && !(control == TransportControl.Time && timeOnSeekBar);
            slot.Element.Visibility = show.ToVisibility();
        }
        optionsButton.Visibility = Visibility.Visible;
        Menus?.SetVisibleControls(controls);
    }

    // Moves each control into its section, in the user's order. Shuffle and repeat leave the bar while they live in the
    // queue header. A pinned control the user keeps in the overflow row goes at the right end, beside the ... button.
    private void ArrangeItems(TransportControl pinned)
    {
        if (ViewModel is null) return;
        var layout = ViewModel.TransportLayout;
        foreach (var panel in sections.Values) panel.Children.Clear();
        foreach (var (section, panel) in sections)
            foreach (var control in layout.Items(section))
                if (control is not (TransportControl.Shuffle or TransportControl.Repeat) || !ViewModel.ShuffleRepeatInQueue)
                    if (slots.TryGetValue(control, out var slot)) panel.Children.Add(slot.Element);
        var pinnedOffBar = PlayerTransportLayout.PinnedOffBar(layout, pinned, ViewModel.ShuffleRepeatInQueue);
        foreach (var slot in slots.Values)
            if ((pinnedOffBar & slot.Control) != 0) RightTransportSection.Children.Add(slot.Element);
        RightTransportSection.Children.Add(optionsButton);
    }

    private void UpdateWidths()
    {
        widths.Clear();
        foreach (var slot in slots.Values)
            widths[slot.Control] = slot.Text is not null ? MeasureTextButton(slot.Element, slot.Text) : OuterWidth(slot.Element);
    }

    private static double MeasureTextButton(Control button, TextBlock text)
    {
        text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Ceiling(text.DesiredSize.Width) + button.Padding.Left + button.Padding.Right + button.Margin.Left + button.Margin.Right;
    }

    private static double OuterWidth(FrameworkElement element)
    {
        var width = double.IsNaN(element.Width) ? element.ActualWidth : element.Width;
        return width + element.Margin.Left + element.Margin.Right;
    }

    // Controls the current media state allows. Shuffle and repeat are always allowed; the bar or queue header places them.
    private TransportControl AllowedControls(bool isVideo)
    {
        var model = ViewModel!;
        var allowed = TransportControl.Previous | TransportControl.Next | TransportControl.Repeat
            | TransportControl.Shuffle | TransportControl.Time | TransportControl.Settings | TransportControl.Open;
        if (model.CanSeek) allowed |= TransportControl.SkipBack | TransportControl.SkipForward;
        if (model.HasChapters) allowed |= TransportControl.Chapters;
        if (model.CanSetVolume) allowed |= TransportControl.Volume;
        if (model.HasMultipleFiles) allowed |= TransportControl.Queue;
        if (!isVideo && model.CanShowSidebar) allowed |= TransportControl.Lyrics;
        if (isVideo && model.CanShowTracks) allowed |= TransportControl.Tracks;
        if (isVideo && model.CanChooseQuality) allowed |= TransportControl.Quality;
        if (model.CanSetVideoFit) allowed |= TransportControl.Fit;
        if (model.CanFullScreen) allowed |= TransportControl.FullScreen | TransportControl.CompactOverlay;
        if (model.CanUseAdvanced) allowed |= TransportControl.Speed;
        if (model.CanShareCurrent) allowed |= TransportControl.Share;
        if (model.CanOpenFileLocation) allowed |= TransportControl.OpenFileLocation;
        if (model.HasMedia) allowed |= TransportControl.Cast;
        return allowed;
    }

    private TransportControl QueueHeaderControlSet() =>
        ViewModel!.ShuffleRepeatInQueue ? TransportControl.Shuffle | TransportControl.Repeat : TransportControl.None;

    private void OnSettingsPanelButtonClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);

    private void OnLyricsButtonClick(object sender, RoutedEventArgs e) => LyricsRequested?.Invoke(this, EventArgs.Empty);

    private void OnQueueButtonClick(object sender, RoutedEventArgs e) => QueueRequested?.Invoke(this, EventArgs.Empty);

    private void OnShareButtonClick(object sender, RoutedEventArgs e) => ShareRequested?.Invoke(this, EventArgs.Empty);

    private void OnCastButtonClick(object sender, RoutedEventArgs e) => CastRequested?.Invoke(this, EventArgs.Empty);

    private void OnOpenButtonClick(object sender, RoutedEventArgs e) => OpenRequested?.Invoke(this, EventArgs.Empty);

    private void OnVideoFitClick(object sender, RoutedEventArgs e) => ViewModel?.ToggleVideoFitCommand.Execute(null);

    // Fit/Fill mode menu opens on right-click or press-and-hold, so a plain click only toggles.
    private void OnVideoFitRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        VideoFitMenuRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void OnVideoFitHolding(object sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState != Microsoft.UI.Input.HoldingState.Started) return;
        VideoFitMenuRequested?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    // Shows a hover scale on the play button, matching the previous main-player behaviour.
    private void OnPlayPauseHoverChanged(object sender, PointerRoutedEventArgs args)
    {
        var target = playButton.IsPointerOver ? 1.12 : 1.0;
        var ease = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 6 };
        var duration = new Duration(TimeSpan.FromMilliseconds(600));
        var storyboard = new Storyboard();
        foreach (var property in new[] { "ScaleX", "ScaleY" })
        {
            var animation = new DoubleAnimation { To = target, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(animation, playScale);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }
        storyboard.Play();
    }

    // Press-and-hold mutes; a plain click opens the volume flyout. Middle-click mutes immediately.
    private void OnVolumePointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (args.GetCurrentPoint(volumeButton).Properties.IsMiddleButtonPressed)
        {
            volumeHoldTriggered = true;
            ViewModel?.ToggleMuteCommand.Execute(null);
            args.Handled = true;
            return;
        }
        volumeHoldTriggered = false;
        volumeHoldTimer ??= CreateVolumeHoldTimer();
        volumeHoldTimer.Start();
    }

    private void OnVolumePointerStopped(object sender, PointerRoutedEventArgs args) => volumeHoldTimer?.Stop();

    private DispatcherQueueTimer CreateVolumeHoldTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(HoldDelayMs);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            volumeHoldTriggered = true;
            ViewModel?.ToggleMuteCommand.Execute(null);
            volumeFlyout.Hide();
        };
        return timer;
    }

    private void OnVolumeFlyoutOpening(object? sender, object e)
    {
        if (!volumeHoldTriggered) return;
        volumeHoldTriggered = false;
        volumeFlyout.Hide();
    }

    private void OnChapterClick(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is not ChapterItem chapter || ViewModel is null) return;
        ViewModel.SeekToChapterAt(chapter.TimeMs);
        chaptersFlyout.Hide();
    }

    // The page slides these along when the room beside the sidebar changes.
    internal UIElement CentreButtons => CenterTransportSection;
    internal UIElement RightButtons => RightTransportSection;

    public void HideFlyouts()
    {
        volumeFlyout.Hide();
        chaptersFlyout.Hide();
    }

    public void ShowVolumeFlyout(FrameworkElement? anchor = null) => volumeFlyout.ShowAt(anchor ?? volumeButton);

    public void ShowChaptersFlyout(FrameworkElement? anchor = null) => chaptersFlyout.ShowAt(anchor ?? chaptersButton);

    public void ShowVideoFitMenu(FlyoutBase flyout)
    {
        videoFitButton.IsChecked = ViewModel?.IsZoomedToFill ?? false;
        flyout.ShowAt(videoFitButton);
    }

    public void SetSettingsChecked(bool isChecked)
    {
        settingsButton.IsChecked = isChecked;
        RefreshLayout(rearrange: false);
    }

    public FrameworkElement CastAnchor => slots[TransportControl.Cast].Element;

    public FrameworkElement OpenAnchor => slots[TransportControl.Open].Element;

    public FrameworkElement TracksAnchor => tracksButton;

    public void FocusPlayPause() => playButton.Focus(FocusState.Keyboard);
}
