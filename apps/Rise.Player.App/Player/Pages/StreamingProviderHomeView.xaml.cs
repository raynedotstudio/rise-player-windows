using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Hub;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

public sealed partial class StreamingProviderHomeView : UserControl
{
    public static readonly DependencyProperty ViewModelProperty = DependencyProperty.Register(
        nameof(ViewModel),
        typeof(StreamingProviderHomeViewModel),
        typeof(StreamingProviderHomeView),
        new PropertyMetadata(null));

    public StreamingProviderHomeView()
    {
        stripWheelHandler = OnStripPointerWheelChanged;
        InitializeComponent();
    }

    public StreamingProviderHomeViewModel? ViewModel
    {
        get => (StreamingProviderHomeViewModel?)GetValue(ViewModelProperty);
        set => SetValue(ViewModelProperty, value);
    }

    private void OnCardContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!LibraryHubController.PrepareCard(args) || args.Item is not LibraryHubEntry entry) return;
        StreamingSectionViewModel.LoadCardArtwork(entry);
    }

    // Set by the page hosting the view; the item menus act through it.
    internal IContentHubHost? Host { get; set; }

    // Cards and song rows get the library's menu, offering only what streamed media allows.
    private void OnItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (Host is null || sender is not UIElement anchor) return;
        for (var current = e.OriginalSource as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is not FrameworkElement { DataContext: { } data } || StreamingSectionViewModel.MenuTargetFor(data) is not { } target) continue;
            if (target.Entry.Paths.Count == 0) return;
            e.Handled = true;
            LibraryContextMenu.ShowEntry(target.Entry, anchor, e.GetPosition(anchor), target.Kind, Host, target.Limit);
            return;
        }
    }

    private void OnCardItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryHubEntry entry)
            entry.OpenCommand?.Execute(null);
    }

    private sealed class StripState
    {
        public required GridView GridView { get; init; }
        public ScrollViewer? ScrollViewer { get; set; }
        public Button? LeftButton { get; set; }
        public Button? RightButton { get; set; }
        public PipsPager? Pager { get; set; }
        public bool SyncingPager { get; set; }
    }

    // A horizontal-only ScrollViewer turns a vertical mouse wheel into sideways scrolling before any event handler
    // runs, so strips do not scroll themselves under a mouse (HorizontalScrollMode="Disabled" in XAML): the wheel then
    // scrolls the page. Arrows, pips, a tilt wheel or Shift+wheel move a strip in code, and touch and pen can still
    // swipe one: their contact enables user scrolling, and the next mouse to enter the strip disables it again.
    private readonly PointerEventHandler stripWheelHandler;

    private readonly Dictionary<GridView, StripState> stripStates = new();

    private void OnHorizontalStripLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not GridView gridView || gridView.Parent is not Grid host) return;
        if (!stripStates.TryGetValue(gridView, out var state))
        {
            var buttons = host.Children.OfType<Button>().ToList();
            state = new StripState
            {
                GridView = gridView,
                LeftButton = buttons.FirstOrDefault(b => Equals(b.Tag, "left")),
                RightButton = buttons.FirstOrDefault(b => Equals(b.Tag, "right")),
                Pager = host.Children.OfType<PipsPager>().FirstOrDefault()
            };
            gridView.SizeChanged += OnStripSizeChanged;
            gridView.AddHandler(UIElement.PointerWheelChangedEvent, stripWheelHandler, true);
            gridView.PointerEntered += OnStripPointerEntered;
            stripStates[gridView] = state;
        }
        AttachStripScrollViewer(state);
    }

    private void OnHorizontalStripUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not GridView gridView || !stripStates.TryGetValue(gridView, out var state)) return;
        gridView.RemoveHandler(UIElement.PointerWheelChangedEvent, stripWheelHandler);
        gridView.PointerEntered -= OnStripPointerEntered;
        gridView.SizeChanged -= OnStripSizeChanged;
        if (state.ScrollViewer is not null)
        {
            state.ScrollViewer.ViewChanged -= OnStripViewChanged;
            state.ScrollViewer.SizeChanged -= OnStripSizeChanged;
        }
        stripStates.Remove(gridView);
    }

    private void AttachStripScrollViewer(StripState state)
    {
        if (state.ScrollViewer is null)
        {
            state.ScrollViewer = FindDescendant<ScrollViewer>(state.GridView);
            if (state.ScrollViewer is not null)
            {
                state.ScrollViewer.ViewChanged += OnStripViewChanged;
                state.ScrollViewer.SizeChanged += OnStripSizeChanged;
            }
            else
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (stripStates.ContainsKey(state.GridView))
                        AttachStripScrollViewer(state);
                });
                return;
            }
        }
        UpdateStripNavigation(state);
    }

    private void OnStripSizeChanged(object sender, SizeChangedEventArgs e)
    {
        foreach (var state in stripStates.Values)
            if (ReferenceEquals(state.GridView, sender) || ReferenceEquals(state.ScrollViewer, sender))
                UpdateStripNavigation(state);
    }

    private void OnStripViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        var state = stripStates.Values.FirstOrDefault(s => ReferenceEquals(s.ScrollViewer, sv));
        if (state is not null) UpdateStripNavigation(state);
    }

    // A plain vertical wheel is left alone, so it scrolls the page. A tilt wheel or Shift+wheel scrolls the strip.
    private void OnStripPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not GridView gridView || !stripStates.TryGetValue(gridView, out var state) || state.ScrollViewer is not { } sv) return;
        var props = e.GetCurrentPoint(gridView).Properties;
        var sideways = props.IsHorizontalMouseWheel || e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift);
        if (!sideways || props.MouseWheelDelta == 0) return;
        // A tilt wheel reports right as positive; Shift+wheel reports down (towards the end) as negative.
        var delta = props.IsHorizontalMouseWheel ? props.MouseWheelDelta : -props.MouseWheelDelta;
        sv.ChangeView(Math.Clamp(sv.HorizontalOffset + delta, 0, sv.ScrollableWidth), null, null, disableAnimation: false);
        e.Handled = true;
    }

    // Switching only on entry never changes the mode in the middle of a touch swipe.
    private void OnStripPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not GridView gridView || !stripStates.TryGetValue(gridView, out var state) || state.ScrollViewer is not { } sv) return;
        var swipe = e.Pointer.PointerDeviceType is Microsoft.UI.Input.PointerDeviceType.Touch or Microsoft.UI.Input.PointerDeviceType.Pen;
        sv.HorizontalScrollMode = swipe ? ScrollMode.Enabled : ScrollMode.Disabled;
    }

    private void OnStripArrowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Parent is not Grid host) return;
        var gridView = host.Children.OfType<GridView>().FirstOrDefault();
        if (gridView is null || !stripStates.TryGetValue(gridView, out var state) || state.ScrollViewer is null) return;
        var sv = state.ScrollViewer;
        var step = Math.Max(200, sv.ViewportWidth * 0.75);
        var direction = Equals(button.Tag, "left") ? -1 : 1;
        var target = Math.Clamp(sv.HorizontalOffset + direction * step, 0, sv.ScrollableWidth);
        sv.ChangeView(target, null, null, disableAnimation: false);
    }

    private void OnStripPagerSelectedIndexChanged(PipsPager sender, PipsPagerSelectedIndexChangedEventArgs args)
    {
        if (sender.Parent is not Grid host) return;
        var gridView = host.Children.OfType<GridView>().FirstOrDefault();
        if (gridView is null || !stripStates.TryGetValue(gridView, out var state) || state.SyncingPager || state.ScrollViewer is null) return;
        var sv = state.ScrollViewer;
        var pageCount = Math.Max(1, sender.NumberOfPages);
        var target = pageCount <= 1 ? 0 : sv.ScrollableWidth * sender.SelectedPageIndex / (pageCount - 1);
        sv.ChangeView(Math.Clamp(target, 0, sv.ScrollableWidth), null, null, disableAnimation: false);
    }

    private static void UpdateStripNavigation(StripState state)
    {
        if (state.ScrollViewer is not { } sv) return;
        var scrollable = sv.ScrollableWidth;
        if (state.LeftButton is not null)
            state.LeftButton.Visibility = (scrollable > 2 && sv.HorizontalOffset > 2) ? Visibility.Visible : Visibility.Collapsed;
        if (state.RightButton is not null)
            state.RightButton.Visibility = (scrollable > 2 && sv.HorizontalOffset < scrollable - 2) ? Visibility.Visible : Visibility.Collapsed;

        if (state.Pager is { } pager)
        {
            var pageCount = scrollable <= 2 || sv.ViewportWidth <= 0
                ? 1
                : Math.Max(2, (int)Math.Ceiling(sv.ExtentWidth / sv.ViewportWidth));
            state.SyncingPager = true;
            try
            {
                pager.NumberOfPages = pageCount;
                pager.Visibility = pageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
                if (pageCount > 1 && scrollable > 0)
                {
                    var index = (int)Math.Round(sv.HorizontalOffset / scrollable * (pageCount - 1));
                    pager.SelectedPageIndex = Math.Clamp(index, 0, pageCount - 1);
                }
            }
            finally { state.SyncingPager = false; }
        }
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested is not null) return nested;
        }
        return null;
    }

    private void OnTrackItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is StreamingTrackRowViewModel track)
            track.PlayCommand.Execute(null);
    }
}

public sealed partial class StreamingSectionTemplateSelector : DataTemplateSelector
{
    public DataTemplate? AlbumGridTemplate { get; set; }
    public DataTemplate? ArtistGridTemplate { get; set; }
    public DataTemplate? HorizontalStripTemplate { get; set; }
    public DataTemplate? HorizontalCompactStripTemplate { get; set; }
    public DataTemplate? TrackListTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container)
    {
        if (item is not StreamingSectionViewModel section) return base.SelectTemplateCore(item, container);

        if (section.IsTrackListLayout) return TrackListTemplate;
        if (section.IsHorizontalLayout)
        {
            // Small horizontal cards render as a 2-row compact quick-picks grid (Spotify/Apple Recently Played style);
            // Medium/Large horizontal cards render as a single-row hero strip.
            var firstSize = section.Cards.Count > 0 ? section.Cards[0].Card.CardWidth : 168;
            return firstSize <= 140 ? HorizontalCompactStripTemplate : HorizontalStripTemplate;
        }
        return section.IsArtistGrid ? ArtistGridTemplate : AlbumGridTemplate;
    }
}
