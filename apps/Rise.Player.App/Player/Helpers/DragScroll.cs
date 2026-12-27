using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player.Helpers;

/// <summary>
/// Scrolls a page while one of its rows is dragged near the top or bottom. A list does so itself, but not one that is as
/// tall as its rows and scrolls with the page around it.
/// </summary>
internal static class DragScroll
{
    private const double EdgeHeight = 80;
    private const double MostPerTick = 16;

    internal static void Attach(ListViewBase list, ScrollViewer page)
    {
        var step = 0.0;
        var timer = list.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(16);
        timer.Tick += (_, _) => page.ChangeView(null, page.VerticalOffset + step, null, disableAnimation: true);
        void Stop() => timer.Stop();

        // The list marks these as handled.
        list.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) =>
        {
            step = Step(e.GetPosition(page).Y, page.ActualHeight);
            if (step == 0) Stop();
            else if (!timer.IsRunning) timer.Start();
        }), handledEventsToo: true);
        list.AddHandler(UIElement.DropEvent, new DragEventHandler((_, _) => Stop()), handledEventsToo: true);
        list.DragItemsCompleted += (_, _) => Stop();
        list.Unloaded += (_, _) => Stop();
    }

    // Faster the nearer the edge.
    private static double Step(double y, double height)
    {
        if (y < EdgeHeight) return -MostPerTick * Math.Min(1, (EdgeHeight - y) / EdgeHeight);
        var below = y - (height - EdgeHeight);
        return below > 0 ? MostPerTick * Math.Min(1, below / EdgeHeight) : 0;
    }
}
