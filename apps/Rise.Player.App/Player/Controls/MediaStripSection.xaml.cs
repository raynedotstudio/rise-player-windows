using System;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;
using Rise.App.Player.ViewModels;
using Windows.System;

namespace Rise.App.Player.Controls;

/// <summary>
/// A titled strip of cards that scrolls sideways: a heading, an optional line under it, and up to three rows of cards
/// with arrow buttons and page dots. The streaming home's shelves and the album page's music videos are all this
/// control, so a strip pages the same way wherever it is. Its cards are a service's items
/// (<see cref="StreamingCardFactory"/>): the strip opens the one clicked and loads each card's picture itself, and
/// the page it is on handles only RightTapped, to say what the menu offers there.
/// </summary>
/// <remarks>
/// A horizontal-only ScrollViewer turns a vertical mouse wheel into sideways scrolling before any event handler runs,
/// so the strip does not scroll itself under a mouse (its scroll modes are disabled in XAML): the wheel then scrolls
/// the page. Arrows, dots, a tilt wheel or Shift+wheel move the strip in code, and touch and pen can still swipe it:
/// their contact enables user scrolling, and the next mouse to enter the strip disables it again.
/// </remarks>
public sealed partial class MediaStripSection : UserControl
{
    // How much of the visible strip one arrow click moves by, and the least it moves.
    private const double ArrowStepShare = 0.75;
    private const double MinArrowStep = 200;
    // Scroll positions closer than this to an end count as being at it.
    private const double EdgeTolerance = 2;
    // The room around the first and last card, which keeps their hover background whole.
    private const double CardRoom = 12;
    // From the side of a card to its picture, which is what lines up with the heading.
    private const double CardInset = 4;
    // A page's own margin is never wider than this. Further off than that there is something else beside the strip.
    private const double WidestMargin = 72;
    private const double ArrowInset = 8;

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(MediaStripSection), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(MediaStripSection), new PropertyMetadata(null, OnSubtitleChanged));

    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(object), typeof(MediaStripSection), new PropertyMetadata(null));

    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
        nameof(ItemTemplate), typeof(DataTemplate), typeof(MediaStripSection), new PropertyMetadata(null));

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(int), typeof(MediaStripSection), new PropertyMetadata(1, OnRowsChanged));

    public static readonly DependencyProperty TextBrushProperty = DependencyProperty.Register(
        nameof(TextBrush), typeof(Brush), typeof(MediaStripSection), new PropertyMetadata(null, OnTextBrushChanged));

    private readonly PointerEventHandler wheelHandler;
    private ScrollViewer? scrollViewer;
    private bool hooked;
    private bool syncingPager;

    public MediaStripSection()
    {
        wheelHandler = OnStripPointerWheelChanged;
        InitializeComponent();
        SizeChanged += (_, _) => ReachEdges();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>A line under the title; the line takes no space when there is none.</summary>
    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public object? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public DataTemplate? ItemTemplate
    {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    /// <summary>How many rows of cards the strip has: one, or two or three for compact cards.</summary>
    public int Rows
    {
        get => (int)GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    /// <summary>The heading's colour, for a page that tints its text; unset, the heading follows the theme.</summary>
    public Brush? TextBrush
    {
        get => (Brush?)GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    /// <summary>What a button beside the title says; there is none without it.</summary>
    internal string? ActionText
    {
        get => ActionButton.Content as string;
        set
        {
            ActionButton.Content = value;
            ActionButton.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(ActionButton, $"{value}, {Title}");
        }
    }

    internal event Action? ActionRequested;

    /// <summary>Raised as a card is opened.</summary>
    internal event Action? CardOpened;

    /// <summary>Readies a card that is not a service's as it comes into view, and starts loading its picture.</summary>
    internal Action<LibraryHubEntry>? Prepare { get; set; }

    private void OnActionClick(object sender, RoutedEventArgs e) => ActionRequested?.Invoke();

    /// <summary>How far along the strip is scrolled.</summary>
    internal double Place
    {
        get => scrollViewer?.HorizontalOffset ?? 0;
        set => VisualTreeHelpers.FindDescendant<ScrollViewer>(Strip)?.ChangeView(value, null, null, disableAnimation: true);
    }

    private void OnStripItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not LibraryHubEntry entry) return;
        CardOpened?.Invoke();
        entry.OpenCommand?.Execute(null);
    }

    private void OnStripContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (Prepare is not { } prepare) StreamingCardFactory.PrepareCard(args);
        else if (LibraryHubController.PrepareCard(args) && args.Item is LibraryHubEntry entry) prepare(entry);
    }

    private static void OnSubtitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((MediaStripSection)d).SubtitleText.Visibility = string.IsNullOrWhiteSpace(e.NewValue as string) ? Visibility.Collapsed : Visibility.Visible;

    private static void OnRowsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var section = (MediaStripSection)d;
        section.Strip.ItemsPanel = (ItemsPanelTemplate)section.Resources[(int)e.NewValue switch
        {
            >= 3 => "ThreeRowPanel",
            2 => "TwoRowPanel",
            _ => "OneRowPanel",
        }];
    }

    private static void OnTextBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var title = ((MediaStripSection)d).TitleText;
        if (e.NewValue is Brush brush) title.Foreground = brush;
        else title.ClearValue(TextBlock.ForegroundProperty);
    }

    // Loaded can come more than once for one stay in the page, so the handlers are attached once per stay.
    private void OnStripLoaded(object sender, RoutedEventArgs e)
    {
        if (hooked) return;
        hooked = true;
        Strip.SizeChanged += OnStripSizeChanged;
        Strip.AddHandler(PointerWheelChangedEvent, wheelHandler, true);
        Strip.PointerEntered += OnStripPointerEntered;
        ReachEdges();
        RefreshNavigation();
    }

    private void OnStripUnloaded(object sender, RoutedEventArgs e)
    {
        if (!hooked) return;
        hooked = false;
        Strip.RemoveHandler(PointerWheelChangedEvent, wheelHandler);
        Strip.PointerEntered -= OnStripPointerEntered;
        Strip.SizeChanged -= OnStripSizeChanged;
        if (scrollViewer is null) return;
        scrollViewer.ViewChanged -= OnStripViewChanged;
        scrollViewer.SizeChanged -= OnStripSizeChanged;
        scrollViewer = null;
    }

    // The cards line up with the page, and scroll on through its margins to the edges of it.
    private void ReachEdges()
    {
        if (!IsLoaded || VisualTreeHelpers.FindAncestor<ScrollViewer>(this) is not { ActualWidth: > 0 } page) return;
        var at = TransformToVisual(page).TransformPoint(default).X;
        var left = MarginOf(at);
        var right = MarginOf(page.ActualWidth - at - ActualWidth);
        Strip.Margin = new Thickness(-CardRoom - left, 0, -CardRoom - right, 0);
        Strip.Padding = new Thickness(CardRoom - CardInset + left, 0, CardRoom - CardInset + right, 4);
        BackButton.Margin = new Thickness(ArrowInset - left, 0, 0, 0);
        ForwardButton.Margin = new Thickness(0, 0, ArrowInset - right, 0);

        static double MarginOf(double distance) => distance is > CardRoom and <= WidestMargin ? distance - CardRoom : 0;
    }

    // The strip's ScrollViewer is part of its template, which is not applied while the strip is collapsed (a section
    // still waiting for its items, say). The strip's first size after that brings this back to find it.
    private void RefreshNavigation()
    {
        if (scrollViewer is null)
        {
            scrollViewer = VisualTreeHelpers.FindDescendant<ScrollViewer>(Strip);
            if (scrollViewer is null) return;
            scrollViewer.ViewChanged += OnStripViewChanged;
            scrollViewer.SizeChanged += OnStripSizeChanged;
        }
        UpdateNavigation();
    }

    private void OnStripSizeChanged(object sender, SizeChangedEventArgs e) => RefreshNavigation();

    private void OnStripViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => UpdateNavigation();

    // A plain vertical wheel is left alone, so it scrolls the page. A tilt wheel or Shift+wheel scrolls the strip.
    private void OnStripPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (scrollViewer is not { } sv) return;
        var props = e.GetCurrentPoint(Strip).Properties;
        var sideways = props.IsHorizontalMouseWheel || e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        if (!sideways || props.MouseWheelDelta == 0) return;
        // A tilt wheel reports right as positive; Shift+wheel reports down (towards the end) as negative.
        var delta = props.IsHorizontalMouseWheel ? props.MouseWheelDelta : -props.MouseWheelDelta;
        ScrollTo(sv, sv.HorizontalOffset + delta);
        e.Handled = true;
    }

    // Switching only on entry never changes the mode in the middle of a touch swipe.
    private void OnStripPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (scrollViewer is not { } sv) return;
        var swipe = e.Pointer.PointerDeviceType is PointerDeviceType.Touch or PointerDeviceType.Pen;
        sv.HorizontalScrollMode = swipe ? ScrollMode.Enabled : ScrollMode.Disabled;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => StepBy(-1);

    private void OnForwardClick(object sender, RoutedEventArgs e) => StepBy(1);

    private void StepBy(int direction)
    {
        if (scrollViewer is not { } sv) return;
        var step = Math.Max(MinArrowStep, sv.ViewportWidth * ArrowStepShare);
        ScrollTo(sv, sv.HorizontalOffset + direction * step);
    }

    private void OnPagerSelectedIndexChanged(PipsPager sender, PipsPagerSelectedIndexChangedEventArgs args)
    {
        if (syncingPager || scrollViewer is not { } sv) return;
        var pageCount = Math.Max(1, sender.NumberOfPages);
        ScrollTo(sv, pageCount <= 1 ? 0 : sv.ScrollableWidth * sender.SelectedPageIndex / (pageCount - 1));
    }

    private static void ScrollTo(ScrollViewer sv, double offset) =>
        sv.ChangeView(Math.Clamp(offset, 0, sv.ScrollableWidth), null, null, disableAnimation: false);

    // Shows each arrow only while there is more that way, and keeps the dots on the page in view.
    private void UpdateNavigation()
    {
        if (scrollViewer is not { } sv || RestingList.IsResting(Strip)) return;
        var scrollable = sv.ScrollableWidth;
        var canScroll = scrollable > EdgeTolerance;
        BackButton.Visibility = canScroll && sv.HorizontalOffset > EdgeTolerance ? Visibility.Visible : Visibility.Collapsed;
        ForwardButton.Visibility = canScroll && sv.HorizontalOffset < scrollable - EdgeTolerance ? Visibility.Visible : Visibility.Collapsed;

        var pageCount = !canScroll || sv.ViewportWidth <= 0
            ? 1
            : Math.Max(2, (int)Math.Ceiling(sv.ExtentWidth / sv.ViewportWidth));
        syncingPager = true;
        try
        {
            Pager.NumberOfPages = pageCount;
            Pager.Visibility = pageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (pageCount > 1 && scrollable > 0)
            {
                var index = (int)Math.Round(sv.HorizontalOffset / scrollable * (pageCount - 1));
                Pager.SelectedPageIndex = Math.Clamp(index, 0, pageCount - 1);
            }
        }
        finally { syncingPager = false; }
    }
}
