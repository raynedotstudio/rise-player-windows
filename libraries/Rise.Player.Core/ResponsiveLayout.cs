using System;

namespace Rise.App.Player;

public readonly record struct PlayerPageMetrics(
    bool CompactLayout,
    double PagePadding,
    double HorizontalMargin,
    double MusicMargin,
    double ControlsPadding,
    double CardMargin,
    double SubtitleSideMargin);

/// <summary>
/// Pure responsive layout rules shared by the player window, sidebar and detail pages.
/// Keeping the maths here makes resizing predictable and unit-testable without UI code.
/// </summary>
public static class ResponsiveLayout
{
    public const double MinimumWindowWidth = 480;
    public const double MinimumWindowHeight = 320;
    public const double DockBreakpoint = 760;
    public const double MinimumSidebarWidth = 200;
    public const double MinimumContentWidth = 260;
    public const double WideSidebarMinimum = 240;
    public const double MaximumSidebarWidth = 720;

    // The docked sidebar never squeezes the content below a usable width, and gives up space first on narrow windows.
    public static double ClampSidebarWidth(double requested, double windowWidth)
    {
        if (windowWidth <= 0) return Math.Clamp(requested, WideSidebarMinimum, MaximumSidebarWidth);
        if (windowWidth >= DockBreakpoint)
        {
            var max = Math.Max(WideSidebarMinimum, Math.Min(MaximumSidebarWidth, windowWidth - 420));
            return Math.Clamp(requested, WideSidebarMinimum, max);
        }
        var minimum = Math.Min(WideSidebarMinimum, Math.Max(MinimumSidebarWidth, windowWidth - MinimumContentWidth));
        var maximum = Math.Max(minimum, Math.Min(MaximumSidebarWidth, windowWidth - MinimumContentWidth));
        return Math.Clamp(requested, minimum, maximum);
    }

    public static PlayerPageMetrics ForPlayerPage(double windowWidth, double columnWidth)
    {
        var width = columnWidth > 0 ? columnWidth : windowWidth;
        var compact = windowWidth < 640 || width < 420;
        return new PlayerPageMetrics(
            CompactLayout: compact,
            PagePadding: width < 340 ? 8 : 16,
            HorizontalMargin: width < 340 ? 8 : 16,
            MusicMargin: Math.Clamp(width * 0.04, 8, 24),
            ControlsPadding: compact ? 10 : 16,
            CardMargin: width < 360 ? 8 : 20,
            SubtitleSideMargin: width < 360 ? 8 : 24);
    }

    // Detail page heroes shrink their artwork on narrow content areas instead of pushing text off screen.
    public static double DetailArtworkSize(double contentWidth)
    {
        if (contentWidth < 420) return 112;
        if (contentWidth < 560) return 144;
        return 180;
    }
}
