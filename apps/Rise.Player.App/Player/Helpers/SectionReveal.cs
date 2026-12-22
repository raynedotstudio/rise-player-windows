using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player;

/// <summary>
/// Makes sections that arrive after a page has opened (top songs, more albums) open the way an expander does: the new
/// section fades and slides in while whatever is below it glides down to make room, instead of jumping.
/// </summary>
internal sealed class SectionReveal
{
    private const double SlideDistance = 28;
    // A long list would otherwise send what is below it flying across the whole page.
    private const double FurthestMove = 320;

    private readonly StackPanel panel;
    private readonly Dictionary<FrameworkElement, double> heights = new();
    private readonly Dictionary<FrameworkElement, SettleAnimation> motions = new();

    private SectionReveal(StackPanel panel) => this.panel = panel;

    internal static void Attach(StackPanel panel)
    {
        var reveal = new SectionReveal(panel);
        panel.SizeChanged += (_, e) => reveal.OnSizeChanged(e);
    }

    private void OnSizeChanged(SizeChangedEventArgs e)
    {
        // Being laid out for the first time or resized with the window is not something arriving.
        var isResize = heights.Count == 0 || Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5;
        var pushed = 0.0;
        foreach (var section in panel.Children.OfType<FrameworkElement>())
        {
            var height = section.Visibility == Visibility.Visible ? section.ActualHeight + panel.Spacing : 0;
            var isNew = heights.GetValueOrDefault(section) == 0 && height > 0;
            var grown = height - heights.GetValueOrDefault(section);
            heights[section] = height;
            if (isResize || height == 0)
            {
                pushed += grown;
                continue;
            }
            if (isNew || Math.Abs(pushed) > 1) Move(section, isNew, pushed);
            pushed += grown;
        }
    }

    private void Move(FrameworkElement section, bool isNew, double pushed)
    {
        if (!motions.TryGetValue(section, out var motion)) motions[section] = motion = new SettleAnimation();
        var from = -Math.Clamp(pushed, -FurthestMove, FurthestMove) - (isNew ? SlideDistance : 0);
        var opacity = isNew ? 0 : motion.Current(section, nameof(UIElement.Opacity), 1);
        var tracks = new List<SettleAnimation.Track> { motion.ShiftY(section, from) };
        if (opacity < 1) tracks.Add(new(section, nameof(UIElement.Opacity), opacity, 1));
        motion.Start(tracks, animate: true);
    }
}
