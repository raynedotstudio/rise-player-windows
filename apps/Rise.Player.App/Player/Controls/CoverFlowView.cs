using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;
using Rise.App.Player.Services;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace Rise.App.Player.Controls;

/// <summary>
/// Cover Flow as a page shows it: the covers, and below them the page of the item in the middle if the user wants that
/// and there is room for it.
/// </summary>
public sealed partial class CoverFlowView : Grid
{
    // Less than this would leave neither the covers nor the page enough.
    private const double LeastHeight = 420;
    private const double LeastPage = 190;
    private const int FadeTime = 140;
    // Covers that are only passed do not have their pages made, which also asks the internet for some of them.
    private static readonly TimeSpan StayTime = TimeSpan.FromMilliseconds(300);

    private readonly CoverFlowItems how;
    private readonly RowDefinition coverRow = new() { Height = new GridLength(1, GridUnitType.Star) };
    private readonly RowDefinition pageRow = new() { Height = new GridLength(0) };
    private readonly Border below = new() { BorderThickness = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed };
    // A page of the hub reaches out of its place by as much as the hub has around its pages.
    private readonly Grid pageHost = new() { Padding = new Thickness(56, 56, 56, 0) };
    private readonly DispatcherQueueTimer stay;
    private object? shownItem;
    private UserControl? shownPage;
    private double bottomInset;
    private bool wantsPage;
    // The share of the page that the covers have, and what it was before they were given another size.
    private double share;
    private double shareBefore;

    internal CoverFlowView(CoverFlowItems how, LibraryCardSize size)
    {
        this.how = how;
        Flow = new CoverFlow(how) { Size = size };
        RowDefinitions.Add(coverRow);
        RowDefinitions.Add(pageRow);
        SetRow(below, 1);
        below.BorderBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"];
        below.Child = pageHost;
        Children.Add(Flow);
        Children.Add(below);
        stay = DispatcherQueue.CreateTimer();
        stay.IsRepeating = false;
        stay.Interval = StayTime;
        stay.OnTick(this, static view => view.ShowPage());
        SizeChanged += (_, _) => Divide();
        // The covers go up to the edges of the window, and the page with them.
        Flow.Loaded += (_, _) => below.Margin = Flow.Margin;
        Flow.MiddleChanged += OnMiddleChanged;
        Flow.Growing += Divide;
        Flow.Rested += ClearPage;
    }

    internal CoverFlow Flow { get; }

    /// <summary>How much of the end something else covers.</summary>
    internal double BottomInset
    {
        get => bottomInset;
        set
        {
            bottomInset = value;
            Divide();
        }
    }

    internal LibraryCardSize Size
    {
        get => Flow.Size;
        set
        {
            shareBefore = share;
            Flow.Size = value;
            Divide();
        }
    }

    /// <summary>Whether the page of the item in the middle is wanted below the covers.</summary>
    internal bool WantsPage
    {
        get => wantsPage;
        set
        {
            if (wantsPage == value) return;
            wantsPage = value;
            Divide();
        }
    }

    private bool ShowsPage => below.Visibility == Visibility.Visible;

    private void Divide()
    {
        var room = ActualHeight - bottomInset;
        var show = wantsPage && how.Page is not null && room >= LeastHeight;
        // The page scrolls behind what covers its end, while the covers stay above it.
        Flow.BottomInset = show ? 0 : bottomInset;
        if (show)
        {
            share = Flow.Size switch { LibraryCardSize.Small => 0.42, LibraryCardSize.Medium => 0.5, _ => 0.6 };
            if (Flow.Grown < 1 && shareBefore > 0) share = shareBefore + (share - shareBefore) * Flow.Grown;
            coverRow.Height = new GridLength(Math.Round(Math.Min(room * share, room - LeastPage)));
            pageRow.Height = new GridLength(1, GridUnitType.Star);
        }
        else
        {
            coverRow.Height = new GridLength(1, GridUnitType.Star);
            pageRow.Height = new GridLength(0);
        }
        if (shownPage is not null) HubScrollInset.Apply(shownPage, bottomInset);
        if (show == ShowsPage) return;
        below.Visibility = show.ToVisibility();
        if (show) OnMiddleChanged();
        else ClearPage();
    }

    private void OnMiddleChanged()
    {
        if (!ShowsPage) return;
        if (Flow.Current is null)
        {
            ClearPage();
            return;
        }
        if (shownPage is not null && !IsShown(Flow.Current))
        {
            pageHost.IsHitTestVisible = false;
            HoverAnimation.FadeTo(pageHost, 0, FadeTime);
        }
        stay.Start();
    }

    // The items are made anew when the library changes. The page follows such changes by itself.
    private bool IsShown(object item) => shownItem is not null && CardLayouts.NameOf(item) == CardLayouts.NameOf(shownItem);

    private void ShowPage()
    {
        if (!ShowsPage || Flow.IsAsleep || Flow.Current is not { } item) return;
        if (Flow.IsMoving)
        {
            stay.Start();
            return;
        }
        if (shownPage is null || !IsShown(item))
        {
            pageHost.Children.Clear();
            pageHost.Opacity = 0;
            (shownItem, shownPage) = (item, how.Page?.Invoke(item));
            if (shownPage is null) return;
            pageHost.Children.Add(shownPage);
            HubScrollInset.Apply(shownPage, bottomInset);
        }
        pageHost.IsHitTestVisible = true;
        HoverAnimation.FadeTo(pageHost, 1, FadeTime);
    }

    private void ClearPage()
    {
        stay.Stop();
        pageHost.Children.Clear();
        (shownItem, shownPage) = (null, null);
    }

    /// <summary>Has the arrow keys move the covers, unless the user is typing or going around with the keyboard.</summary>
    internal void TakeFocusSoon() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (!IsLoaded || XamlRoot is null || Flow.IsAsleep || Visibility == Visibility.Collapsed) return;
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or RichEditBox or Control { FocusState: FocusState.Keyboard }) return;
        Flow.Focus(FocusState.Programmatic);
    });

    /// <summary>
    /// Moves the covers for an arrow key that a button of the page did not take, such as after a menu was closed. In the
    /// page below, the arrow keys are for that page.
    /// </summary>
    internal void TakeKey(KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key is not (VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down)) return;
        for (var from = e.OriginalSource as DependencyObject; from is not null; from = VisualTreeHelper.GetParent(from))
            if (ReferenceEquals(from, below)) return;
        Flow.TakeKey(e);
    }
}
