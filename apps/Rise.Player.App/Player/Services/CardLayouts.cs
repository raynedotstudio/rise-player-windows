using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Controls;
using Rise.App.Player.Helpers;
using Windows.Foundation;

namespace Rise.App.Player.Services;

/// <summary>How a page shows its cards, in the order of the switch that chooses it.</summary>
internal enum CardLayout
{
    Vertical,
    Horizontal,
    CoverFlow,
}

/// <summary>
/// Shows a page's items in its list of cards or as Cover Flow, whichever the user wants. Only the one that is shown has
/// the items, so the other takes no memory.
/// </summary>
/// <param name="list">What is hidden for Cover Flow: the list of cards or what holds it.</param>
internal sealed class CardLayouts(UserControl page, FrameworkElement list, ListViewBase cards, Func<CoverFlowItems> how)
{
    private CoverFlowView? view;
    private CoverFlow? flow;
    private bool wantsPage;
    private object? source;
    private IReadOnlyList<object> items = [];
    private IReadOnlyList<(int First, string Name)> groups = [];
    private LibraryCardSize size = LibraryCardSize.Medium;
    private bool isShown = true;
    private CardLayout? layout;

    // The item the user was at when the view last changed, and where the list was put for it. Until the user goes on from
    // there, the item stays the same however often the view changes, and the views they come back to are as they were.
    private object? anchor;
    private Spot landed;
    private readonly Dictionary<CardLayout, Spot> left = [];

    private readonly record struct Spot(double Offset, double Width)
    {
        internal bool IsAt(Spot other) => Math.Abs(Offset - other.Offset) < 2 && Math.Abs(Width - other.Width) < 1;
    }

    // The height of a group's name, which stays at the top of the list.
    private const double GroupNameHeight = 44;

    internal bool IsFlow { get; private set; }

    /// <summary>Raised once the page has another view, which scrolls elsewhere or not at all.</summary>
    internal event EventHandler? Changed;

    /// <summary>Whether there is anything to show.</summary>
    internal bool IsShown
    {
        get => isShown;
        set
        {
            isShown = value;
            Place();
        }
    }

    internal LibraryCardSize Size
    {
        get => size;
        set
        {
            size = value;
            if (view is not null) view.Size = value;
        }
    }

    /// <param name="newSource">What the list of cards gets.</param>
    /// <param name="newItems">The same items in the order they are shown in.</param>
    internal void Show(object? newSource, IReadOnlyList<object> newItems, IReadOnlyList<(int First, string Name)> newGroups, bool keepPlace = false)
    {
        var kept = keepPlace && IsFlow && flow?.Current is { } current ? PlaceOf(current) : 0;
        (source, items, groups) = (newSource, newItems, newGroups);
        Forget();
        if (IsFlow) flow!.Show(items, groups, kept < 0 ? 0 : kept);
        else if (!ReferenceEquals(cards.ItemsSource, source)) cards.ItemsSource = source;

        // The items are made anew each time, so it is looked for by what it is. When it is gone, the next one is there.
        int PlaceOf(object item)
        {
            var name = NameOf(item);
            for (var i = 0; i < newItems.Count; i++)
                if (NameOf(newItems[i]) == name) return i;
            var last = IndexOf(item);
            return Math.Min(last, newItems.Count - 1);
        }
    }

    /// <summary>Adds to a page's menu whether the page of the item in the middle is shown below its Cover Flow.</summary>
    /// <param name="name">What the page's choices are kept under.</param>
    internal void AddPageOption(PageMenu menu, string name)
    {
        var key = name + ".FlowPage";
        wantsPage = HubViews.IsOn(key, false);
        if (view is not null) view.WantsPage = wantsPage;
        var line = new MenuFlyoutSeparator();
        var item = new ToggleMenuFlyoutItem { Text = Strings.Get("Hub_Toggle_FlowPage") };
        item.Click += (_, _) =>
        {
            HubViews.Set(key, wantsPage = item.IsChecked);
            if (view is not null) view.WantsPage = wantsPage;
        };
        if (menu.Items.Count > 0) menu.Items.Add(line);
        menu.Items.Add(item);
        menu.Preparing += () =>
        {
            line.Visibility = item.Visibility = IsFlow.ToVisibility();
            item.IsChecked = wantsPage;
        };
    }

    internal static string? NameOf(object item) => item is LibraryHubEntry { Paths: [var path, ..] } entry ? $"{entry}\n{path}" : item.ToString();

    private int IndexOf(object item)
    {
        for (var i = 0; i < items.Count; i++)
            if (ReferenceEquals(items[i], item)) return i;
        return -1;
    }

    /// <summary>Shows the items another way, starting where the user is.</summary>
    /// <param name="template">The name of the card for the list; none for Cover Flow.</param>
    internal void Use(CardLayout newLayout, string? template)
    {
        if (layout == newLayout) return;
        var before = PlacesNow();
        Remember();
        layout = newLayout;
        var toFlow = newLayout == CardLayout.CoverFlow;
        if (toFlow == IsFlow)
        {
            UseCard();
            GoToAnchor(before);
            return;
        }
        IsFlow = toFlow;
        if (toFlow)
        {
            if (flow is null)
            {
                view = new CoverFlowView(how(), size) { WantsPage = wantsPage };
                flow = view.Flow;
                Grid.SetRow(view, Grid.GetRow(list));
                ((Grid)page.Content).Children.Add(view);
                // A page that is opened or gone back to has its arrow keys move the covers at once.
                view.Loaded += (_, _) => view.TakeFocusSoon();
                page.KeyDown += (_, e) =>
                {
                    if (IsFlow && isShown) view.TakeKey(e);
                };
            }
            cards.ItemsSource = null;
            // Laid out once more while it can still be seen, so that whatever follows its scrolling finds it at its start.
            if (cards.IsLoaded) cards.UpdateLayout();
            Place();
            flow.Show(items, groups, Math.Max(0, IndexOfAnchor()));
            if (before is not null) flow.ArriveFrom(before, page.Content);
            view!.TakeFocusSoon();
        }
        else
        {
            UseCard();
            // The covers stay until the cards are where they should be.
            isFlowLeaving = flow is not null;
            if (before is not null) StopListTransitions();
            cards.ItemsSource = source;
            Place();
            GoToAnchor(before);
        }
        InsetAgain();
        Changed?.Invoke(this, EventArgs.Empty);

        void UseCard()
        {
            if (template is not null) cards.ItemTemplate = (DataTemplate)Application.Current.Resources[template];
        }
    }

    /// <summary>Has the items another size, and the user stay where they are among them.</summary>
    /// <param name="change">Gives the cards their new size.</param>
    internal void Resize(LibraryCardSize newSize, Action change)
    {
        var before = IsFlow ? null : PlacesNow();
        Remember();
        left.Clear();
        Size = newSize;
        change();
        if (!IsFlow) GoToAnchor(before);
    }

    private void InsetAgain() => page.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => HubScrollInset.Again(page));

    // Where the covers are that the user sees, for them to go on from there in another view.
    private Dictionary<object, Rect>? PlacesNow()
    {
        if (!Motion.IsOn || !isShown || !page.IsLoaded || layout is null) return null;
        return IsFlow || isFlowLeaving ? flow?.PlacesOn(page.Content) : cards.IsLoaded ? CoverMoves.PlacesIn(cards, items, page.Content) : null;
    }

    private ScrollViewer? Scroller => cards.IsLoaded ? VisualTreeHelpers.FindDescendant<ScrollViewer>(cards) : null;

    private Spot Here => new(Scroller?.VerticalOffset ?? 0, cards.ActualWidth);

    private int IndexOfAnchor() => anchor is null ? -1 : IndexOf(anchor);

    private void Forget()
    {
        StopSettling();
        anchor = null;
        left.Clear();
    }

    private void Remember()
    {
        if (layout is not { } now) return;
        // Changed again before the list was where it should be, which is still where the user is.
        if (framesLeft > 0)
        {
            StopSettling();
            return;
        }
        var index = IndexOfAnchor();
        if (IsFlow)
        {
            if (index >= 0 && ReferenceEquals(flow!.Current, anchor)) return;
            Forget();
            anchor = flow!.Current;
            return;
        }
        if (Scroller is null) return;
        if (index < 0 || !Here.IsAt(landed))
        {
            Forget();
            anchor = FirstSeen();
        }
        left[now] = Here;
    }

    // What is above is blurred, as is an item that is scrolled past the top by more than half.
    private double SharpFrom => ScrollEdge.Soft + (groups.Count > 0 ? GroupNameHeight : 0);

    private object? FirstSeen()
    {
        if (items.Count == 0 || Scroller is not { } scroller) return null;
        // It is at the start, whatever part of the first row is below the top.
        if (scroller.VerticalOffset < 1) return items[0];
        var first = cards.ItemsPanelRoot is ItemsWrapGrid { FirstVisibleIndex: > 0 and var seen } ? seen : 0;
        for (var i = first; i < items.Count; i++)
        {
            if (cards.ContainerFromItem(items[i]) is not FrameworkElement container) break;
            if (PlaceIn(scroller, container) - scroller.VerticalOffset + container.ActualHeight / 2 >= SharpFrom) return items[i];
        }
        return items[Math.Min(first, items.Count - 1)];
    }

    // How far down in the list it is. Where it is on screen is not known for certain just after the list has scrolled.
    private static double PlaceIn(ScrollViewer scroller, FrameworkElement container)
    {
        var place = 0d;
        for (UIElement? at = container; at is not null && !ReferenceEquals(at, scroller.Content); at = VisualTreeHelper.GetParent(at) as UIElement)
            place += at.ActualOffset.Y;
        return place;
    }

    // The size of the cards is only known for certain once they have been drawn, a frame or two after they have changed.
    private const int SettleFrames = 12;
    private const int RestFrames = 3;
    private double? known;
    private int framesLeft;
    private int framesAtRest;
    private Dictionary<object, Rect>? comingFrom;
    private bool isFlowLeaving;
    private bool isUnseen;
    // The list's own animation of new cards, which would hold them in their places at first.
    private TransitionCollection? listTransitions;
    private bool isWithoutTransitions;

    private void StopListTransitions()
    {
        if (isWithoutTransitions) return;
        (isWithoutTransitions, listTransitions) = (true, cards.ItemContainerTransitions);
        cards.ItemContainerTransitions = [];
    }

    private void GiveListTransitions()
    {
        if (!isWithoutTransitions) return;
        isWithoutTransitions = false;
        cards.ItemContainerTransitions = listTransitions;
    }

    // Puts the list where it was when it was last left, or else has the item at the top of what is sharp.
    // The cards are seen from then on, coming from where they were before.
    private void GoToAnchor(Dictionary<object, Rect>? before)
    {
        StopSettling();
        if (!cards.IsLoaded || IndexOfAnchor() < 0)
        {
            Reveal();
            GiveListTransitions();
            return;
        }
        comingFrom = before;
        (isUnseen, ElementCompositionPreview.GetElementVisual(cards).Opacity) = (true, 0);
        cards.UpdateLayout();
        known = layout is { } now && left.TryGetValue(now, out var spot) && Math.Abs(spot.Width - cards.ActualWidth) < 1 ? spot.Offset : null;
        // Going to the item first makes the right ones at once.
        if (IndexOfAnchor() > 0) cards.ScrollIntoView(anchor, ScrollIntoViewAlignment.Leading);
        cards.UpdateLayout();
        IsAtAnchor();
        (framesLeft, framesAtRest) = (SettleFrames, 0);
        CompositionTarget.Rendering += OnSettling;
    }

    private void OnSettling(object? sender, object e)
    {
        framesAtRest = IsAtAnchor() ? framesAtRest + 1 : 0;
        if (framesAtRest == 1) Reveal();
        if (framesLeft == 1 || framesAtRest >= RestFrames) StopSettling();
        else framesLeft--;
    }

    private void StopSettling()
    {
        if (framesLeft <= 0) return;
        framesLeft = 0;
        CompositionTarget.Rendering -= OnSettling;
        Reveal();
        GiveListTransitions();
    }

    private void Reveal()
    {
        if (isFlowLeaving)
        {
            isFlowLeaving = false;
            if (!IsFlow) flow!.Show([], [], 0);
            Place();
            InsetAgain();
        }
        if (!isUnseen) return;
        isUnseen = false;
        ElementCompositionPreview.GetElementVisual(cards).Opacity = 1;
        if (comingFrom is not null && !IsFlow) CoverMoves.Arrive(cards, items, comingFrom, page.Content);
        comingFrom = null;
    }

    // Scrolls there if the list is elsewhere.
    private bool IsAtAnchor()
    {
        if (Scroller is not { } scroller || IndexOfAnchor() is var index && index < 0) return true;
        var offset = known ?? 0;
        if (known is null && index > 0)
        {
            if (cards.ContainerFromItem(anchor) is not FrameworkElement container)
            {
                cards.ScrollIntoView(anchor, ScrollIntoViewAlignment.Leading);
                return false;
            }
            offset = PlaceIn(scroller, container) - SharpFrom;
        }
        offset = Math.Clamp(offset, 0, scroller.ScrollableHeight);
        landed = new Spot(offset, cards.ActualWidth);
        if (Math.Abs(scroller.VerticalOffset - offset) < 1) return true;
        scroller.ChangeView(null, offset, null, disableAnimation: true);
        return false;
    }

    private void Place()
    {
        list.Visibility = (isShown && !IsFlow).ToVisibility();
        if (view is null) return;
        view.Visibility = (isShown && (IsFlow || isFlowLeaving)).ToVisibility();
        flow!.Visibility = view.Visibility;
    }

    /// <summary>Shows the pictures again, once items have other ones.</summary>
    internal void RefreshPictures()
    {
        if (IsFlow) flow!.RefreshPictures();
    }

    /// <summary>What the cover of an item is shown with, for an animation that takes it to its page or back.</summary>
    internal UIElement? CoverOf(object item) => IsFlow && ReferenceEquals(flow!.Current, item) ? flow.MiddleCover : null;

    /// <summary>Told when an item's cover is on its way back from its page.</summary>
    internal void AwaitCover() => flow?.AwaitMiddle();

    /// <summary>Has an item in the middle, if it is there.</summary>
    internal void GoTo(object item)
    {
        if (IsFlow && IndexOf(item) is >= 0 and var index) flow!.JumpTo(index);
    }
}
