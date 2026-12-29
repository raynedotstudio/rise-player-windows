using System;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Helpers;
using Rise.App.Player.Services;

namespace Rise.App.Player.Controls;

/// <summary>
/// A page's shelves, one below the other. A shelf far from what is on screen is taken apart and leaves its height behind,
/// and is made again when it comes near. A page can have seventy shelves, and each takes about a megabyte.
/// </summary>
public sealed partial class ShelfList : ItemsControl
{
    // A shelf is made well before it can be seen, and taken apart further off, so that a little scrolling does neither.
    private const double MakeWithin = 900;
    private const double KeepWithin = 1500;

    // How far along each shelf was, for when it is made again.
    private readonly ConditionalWeakTable<object, StrongBox<double>> places = [];

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is not ContentPresenter shelf) return;
        shelf.EffectiveViewportChanged -= OnShelfMoved;
        shelf.EffectiveViewportChanged += OnShelfMoved;
    }

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        if (element is ContentPresenter shelf)
        {
            shelf.EffectiveViewportChanged -= OnShelfMoved;
            shelf.ClearValue(MinHeightProperty);
        }
        base.ClearContainerForItemOverride(element, item);
    }

    private void OnShelfMoved(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        var shelf = (ContentPresenter)sender;
        var distance = args.BringIntoViewDistanceY;
        if (shelf.Content is null)
        {
            if (distance < MakeWithin) Make(shelf);
        }
        // One without a height yet has not been laid out.
        else if (PerformancePlan.Current.RestsLists && distance > KeepWithin && shelf.ActualHeight > 0) TakeApart(shelf);
    }

    private void TakeApart(ContentPresenter shelf)
    {
        if (VisualTreeHelpers.FindDescendant<MediaStripSection>(shelf) is { Place: > 0 } strip)
            places.AddOrUpdate(shelf.Content, new(strip.Place));
        shelf.MinHeight = shelf.ActualHeight;
        shelf.Content = null;
        shelf.ContentTemplate = null;
        MemoryTrimmer.TrimSoon();
    }

    private void Make(ContentPresenter shelf)
    {
        if (ItemFromContainer(shelf) is not { } item) return;
        shelf.ContentTemplate = ItemTemplateSelector?.SelectTemplate(item, shelf) ?? ItemTemplate;
        shelf.Content = item;
        // The height stays until the shelf has its own, so that the page does not jump.
        shelf.LayoutUpdated += OnLaidOut;

        void OnLaidOut(object? sender, object e)
        {
            shelf.LayoutUpdated -= OnLaidOut;
            if (!ReferenceEquals(shelf.Content, item)) return;
            if (places.TryGetValue(item, out var place) && VisualTreeHelpers.FindDescendant<MediaStripSection>(shelf) is { } strip)
                strip.Place = place.Value;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (ReferenceEquals(shelf.Content, item)) shelf.ClearValue(MinHeightProperty);
            });
        }
    }
}
