using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;

namespace Rise.App.Player.Controls;

/// <summary>
/// Shows the lyrics at the current line as soon as they open. The player, the hub and the pop-out player share one
/// panel. It makes its lines again each time it moves, and scrolls before they have a place, which leads to the top.
/// </summary>
internal sealed class LyricsPlace
{
    // Long enough for the panel to hear that it is open, and to have its final size and colours.
    private static readonly TimeSpan Between = TimeSpan.FromMilliseconds(75);
    private const int Times = 8;
    private static readonly ConditionalWeakTable<FrameworkElement, LyricsPlace> Known = [];

    private readonly FrameworkElement panel;
    private readonly DispatcherQueueTimer settled;
    private ScrollView? scroller;
    private int placed;

    private LyricsPlace(FrameworkElement panel)
    {
        this.panel = panel;
        settled = panel.DispatcherQueue.CreateTimer();
        settled.Interval = Between;
        settled.OnTick(this, static place =>
        {
            place.PlaceAgain();
            if (++place.placed >= Times) place.settled.Stop();
        });
        // The panel has its own handler from when it was made, so this one comes after it.
        panel.Loaded += (_, _) => OnLoaded();
    }

    /// <summary>To be called before the panel is put on screen. Calling it again does nothing.</summary>
    internal static void Keep(UIElement? lyrics)
    {
        if (lyrics is FrameworkElement panel) Known.GetValue(panel, static p => new LyricsPlace(p));
    }

    /// <summary>To be called as the panel is opened.</summary>
    internal static void Settle(UIElement? lyrics)
    {
        if (lyrics is FrameworkElement panel && Known.TryGetValue(panel, out var place)) place.Settle();
    }

    private void OnLoaded()
    {
        if (scroller is null && VisualTreeHelpers.FindDescendant<ScrollView>(panel) is { } found)
        {
            scroller = found;
            scroller.ScrollAnimationStarting += OnScrollStarting;
            // Done later, it would take the lines away from their place again.
            ScrollEdge.Wrap(found);
        }
        Settle();
    }

    private void Settle()
    {
        placed = 0;
        settled.Start();
        PlaceAgain();
    }

    // The panel goes back to the current line when its size changes.
    private void PlaceAgain()
    {
        if (!panel.IsLoaded) return;
        panel.UpdateLayout();
        var margin = panel.Margin;
        panel.Margin = new Thickness(margin.Left, margin.Top, margin.Right, margin.Bottom + 1);
        panel.UpdateLayout();
        panel.Margin = margin;
        panel.UpdateLayout();
    }

    // Lyrics that have just opened start at their line, with no scrolling to it.
    private void OnScrollStarting(ScrollView sender, ScrollingScrollAnimationStartingEventArgs args)
    {
        if (!settled.IsRunning) return;
        var jump = CompositionTarget.GetCompositorForCurrentThread().CreateVector3KeyFrameAnimation();
        jump.InsertKeyFrame(1, new Vector3(args.EndPosition, 0));
        jump.Duration = TimeSpan.FromMilliseconds(1);
        args.Animation = jump;
    }
}
