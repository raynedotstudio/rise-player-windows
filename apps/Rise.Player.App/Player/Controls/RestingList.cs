using System;
using System.Collections.Generic;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>
/// Frees the rows or cards of a list nobody can see, and makes them again where they were when it is next shown. Pages
/// are kept so that going back to one finds it as it was, but a screenful of cards takes several megabytes. The page
/// itself, with its search text, sort order and scroll position, stays. A page that is not shown has to be out of the
/// window: Windows frees nothing of a list that is only hidden.
/// </summary>
public sealed class RestingList
{
    // How far off the page a list on it can be and still have its cards, and their covers. It can come into view with
    // the next turns of the wheel.
    private const double NearCards = 1400;
    private const double NearCovers = 700;
    private static readonly TimeSpan FarTime = TimeSpan.FromSeconds(3);
    private static readonly HashSet<RestingList> Shown = [];
    private static DependencyObject? coveredRoot;

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(RestingList), new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(object), typeof(RestingList), new PropertyMetadata(null));

    private readonly ListViewBase list;
    private readonly DispatcherQueueTimer timer;
    private object? source;
    private int firstIndex;
    private double horizontalOffset;
    private double verticalOffset;
    private double height;
    private bool isHidden;
    private bool isAway;
    private double distance;
    private bool isChangingSource;

    private RestingList(ListViewBase list)
    {
        this.list = list;
        timer = list.DispatcherQueue.CreateTimer();
        timer.IsRepeating = false;
        timer.OnTick(this, static resting => resting.Rest());
        list.Loaded += (_, _) => OnLoaded();
        list.EffectiveViewportChanged += (_, args) => OnMoved(args.BringIntoViewDistanceY);
        list.Unloaded += (_, _) => OnUnloaded();
        // An unloaded list no longer knows how tall it was.
        list.SizeChanged += (_, e) =>
        {
            if (source is null) height = e.NewSize.Height;
        };
        list.RegisterPropertyChangedCallback(ItemsControl.ItemsSourceProperty, (_, _) => OnSourceChanged());
    }

    public static bool GetIsEnabled(ListViewBase list) => (bool)list.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(ListViewBase list, bool value) => list.SetValue(IsEnabledProperty, value);

    /// <summary>What is covered has changed. A static event, so only listen while on a page.</summary>
    internal static event Action? CoveredChanged;

    /// <summary>Told when something covers everything in <paramref name="root"/>, and null when nothing does.</summary>
    internal static void SetCovered(DependencyObject? root)
    {
        if (ReferenceEquals(coveredRoot, root)) return;
        coveredRoot = root;
        foreach (var shown in new List<RestingList>(Shown)) shown.GoAway(IsCovered(shown.list));
        CoveredChanged?.Invoke();
    }

    /// <summary>Whether <paramref name="element"/> is behind something that covers its page.</summary>
    internal static bool IsCovered(DependencyObject element)
    {
        if (coveredRoot is null) return false;
        for (DependencyObject? at = element; at is not null; at = VisualTreeHelper.GetParent(at))
            if (ReferenceEquals(at, coveredRoot)) return true;
        return false;
    }

    /// <summary>Whether the list has put its items aside.</summary>
    internal static bool IsResting(ListViewBase list) => list.GetValue(StateProperty) is RestingList { source: not null };

    /// <summary>Puts the list's items back now, for something that needs one before the list has been shown.</summary>
    internal static void Wake(ListViewBase list) => (list.GetValue(StateProperty) as RestingList)?.Wake();

    /// <summary>Gives a list new items and leaves it scrolled to where it was.</summary>
    internal static void KeepPlace(ListViewBase list, Action change)
    {
        var resting = list.GetValue(StateProperty) as RestingList;
        var isResting = resting?.source is not null;
        var scroll = VisualTreeHelpers.FindDescendant<ScrollViewer>(list);
        var (first, x, y) = isResting
            ? (resting!.firstIndex, resting.horizontalOffset, resting.verticalOffset)
            : (FirstVisible(list), scroll?.HorizontalOffset ?? 0, scroll?.VerticalOffset ?? 0);
        change();
        GoTo(list, first, x, y);
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ListViewBase list && list.GetValue(StateProperty) is null) list.SetValue(StateProperty, new RestingList(list));
    }

    private void OnLoaded()
    {
        Shown.Add(this);
        GoAway(IsCovered(list));
    }

    // Moving a list raises Unloaded after it has been loaded in its new place.
    private void OnUnloaded()
    {
        if (list.IsLoaded) return;
        Shown.Remove(this);
        GoAway(true);
    }

    private void GoAway(bool isNow)
    {
        isAway = isNow;
        Update();
    }

    private void Update()
    {
        var isFar = distance > NearCards;
        if (!isAway && !isFar)
        {
            Wake();
            return;
        }
        isHidden = true;
        if (!PerformancePlan.Current.RestsLists) return;
        // A page left for less than this comes back as it was, with nothing to make again, which takes long enough to feel.
        timer.Interval = isAway ? PerformancePlan.Current.ListRestDelay : FarTime;
        timer.Start();
    }

    // A list that scrolls with its page makes its cards wherever on the page it is.
    private void OnMoved(double newDistance)
    {
        var (wasNear, isNear) = (distance < NearCovers, newDistance < NearCovers);
        var isFarChanged = distance > NearCards != newDistance > NearCards;
        distance = newDistance;
        if (isFarChanged) Update();
        if (wasNear == isNear) return;
        if (isNear) CardCovers.TakeBackIn(list);
        else if (PerformancePlan.Current.RestsLists) CardCovers.LetGoIn(list);
    }

    // The page has given the list something else to show, which replaces what was put aside.
    private void OnSourceChanged()
    {
        if (isChangingSource) return;
        if (source is not null)
        {
            source = null;
            list.ClearValue(FrameworkElement.MinHeightProperty);
        }
        if (isHidden && PerformancePlan.Current.RestsLists) timer.Start();
    }

    private void Rest()
    {
        if (!isHidden || source is not null || list.ItemsSource is not { } items) return;
        firstIndex = FirstVisible(list);
        var scroll = VisualTreeHelpers.FindDescendant<ScrollViewer>(list);
        horizontalOffset = scroll?.HorizontalOffset ?? 0;
        verticalOffset = scroll?.VerticalOffset ?? 0;
        // A list inside a scrolling page keeps its height, so that the page stays where it was scrolled to.
        if (height > 0) list.MinHeight = height;
        source = items;
        CardCovers.LetGoIn(list);
        SetSource(null);
        if (!list.IsLoaded)
        {
            // A list out of the window keeps what was in its cards, until it is told that they will look different.
            var template = list.ItemTemplate;
            list.ItemTemplate = null;
            list.ItemTemplate = template;
        }
        MemoryTrimmer.TrimSoon();
    }

    private void Wake()
    {
        isHidden = false;
        timer.Stop();
        if (source is not { } items) return;
        source = null;
        SetSource(items);
        list.ClearValue(FrameworkElement.MinHeightProperty);
        GoTo(list, firstIndex, horizontalOffset, verticalOffset);
    }

    private static int FirstVisible(ListViewBase list) => list.ItemsPanelRoot switch
    {
        ItemsStackPanel stack => stack.FirstVisibleIndex,
        ItemsWrapGrid grid => grid.FirstVisibleIndex,
        _ => -1,
    };

    private static void GoTo(ListViewBase list, int firstIndex, double horizontalOffset, double verticalOffset)
    {
        if (horizontalOffset <= 0 && verticalOffset <= 0) return;
        // Going to the item first makes the right ones at once; the offset then puts it exactly where it was.
        if (firstIndex >= 0 && firstIndex < list.Items.Count) list.ScrollIntoView(list.Items[firstIndex], ScrollIntoViewAlignment.Leading);
        list.UpdateLayout();
        VisualTreeHelpers.FindDescendant<ScrollViewer>(list)?.ChangeView(horizontalOffset, verticalOffset, null, disableAnimation: true);
    }

    private void SetSource(object? items)
    {
        isChangingSource = true;
        try { list.ItemsSource = items; }
        finally { isChangingSource = false; }
    }
}
