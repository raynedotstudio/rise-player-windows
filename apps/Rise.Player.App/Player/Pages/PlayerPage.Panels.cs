using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Controls;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Acrylic cannot see the visualiser, as WinUI shows a swap chain on its own. The visualiser therefore blurs what is behind the
// song card and the sidebar itself, and has to know where they are, also while they move.
public sealed partial class PlayerPage
{
    // Longer than anything takes to move here.
    private static readonly TimeSpan PanelsMove = TimeSpan.FromMilliseconds(700);

    private bool isFollowingPanels;
    private long panelsMoved;
    // How the card is lifted above the controls, as HoverAnimation does it.
    private (double From, double To, long Started) cardLift;

    private double CardLiftNow
    {
        get
        {
            if (!Motion.IsOn) return cardLift.To;
            var left = 1 - Math.Clamp(Stopwatch.GetElapsedTime(cardLift.Started).TotalMilliseconds / MediaSidebar.StretchMilliseconds, 0, 1);
            return cardLift.To + ((cardLift.From - cardLift.To) * left * left * left);
        }
    }

    // Something has moved, or starts to.
    private void FollowPanels()
    {
        if (Visualiser is null) return;
        panelsMoved = Stopwatch.GetTimestamp();
        if (isFollowingPanels) return;
        isFollowingPanels = true;
        CompositionTarget.Rendering += OnFollowingPanels;
    }

    private void OnFollowingPanels(object? sender, object e)
    {
        ShowPanels();
        if (Stopwatch.GetElapsedTime(panelsMoved) < PanelsMove) return;
        isFollowingPanels = false;
        CompositionTarget.Rendering -= OnFollowingPanels;
    }

    private void ShowPanels()
    {
        if (Visualiser is null || hasMedia || !(showsVisualiser || isModeChanging)) return;
        var panels = new List<VisualiserPanel>();
        var origin = VideoArea.ActualOffset;
        if (CompactTrackCard is { Visibility: Visibility.Visible, ActualWidth: > 0 } card)
        {
            // It fades in and out where it is.
            var strength = isModeChanging ? Part(ModeChangeNow().At, 0.4, 0.95) : 1;
            var at = card.ActualOffset;
            panels.Add(new(at.X - origin.X, at.Y - origin.Y + CardLiftNow, card.ActualWidth, card.ActualHeight, card.CornerRadius.TopLeft, strength));
        }
        if (sidebar.PanelNow is { } panel)
        {
            var host = SidebarHost.ActualOffset;
            panels.Add(panel with { X = panel.X + host.X - origin.X, Y = panel.Y + host.Y - origin.Y });
        }
        Visualiser.ShowPanels(panels);
    }
}
