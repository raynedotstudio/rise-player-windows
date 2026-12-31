using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;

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

    internal void Use(CardLayout layout)
    {
        var toFlow = layout == CardLayout.CoverFlow;
        if (toFlow == IsFlow) return;
        IsFlow = toFlow;
        if (toFlow)
        {
            var first = FirstSeen();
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
            flow.Show(items, groups, first);
            view!.TakeFocusSoon();
        }
        else
        {
            var middle = flow?.Current;
            flow?.Show([], [], 0);
            cards.ItemsSource = source;
            Place();
            if (middle is not null && cards.IsLoaded && IndexOf(middle) > 0)
            {
                cards.UpdateLayout();
                cards.ScrollIntoView(middle);
            }
        }
        page.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => HubScrollInset.Again(page));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private int FirstSeen() => cards.ItemsPanelRoot is ItemsWrapGrid { FirstVisibleIndex: > 0 and var first } && first < items.Count ? first : 0;

    private void Place()
    {
        list.Visibility = (isShown && !IsFlow).ToVisibility();
        if (view is null) return;
        view.Visibility = (isShown && IsFlow).ToVisibility();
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
