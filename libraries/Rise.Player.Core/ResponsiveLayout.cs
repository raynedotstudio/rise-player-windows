using Rise.Library.Native;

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
/// Delegates layout math to the native Rust core (`rise_core`).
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

    public static double ClampSidebarWidth(double requested, double windowWidth) =>
        RiseCoreNative.ClampSidebarWidth(requested, windowWidth);

    public static PlayerPageMetrics ForPlayerPage(double windowWidth, double columnWidth)
    {
        var raw = RiseCoreNative.GetPlayerPageMetrics(windowWidth, columnWidth);
        return new PlayerPageMetrics(
            CompactLayout: raw.CompactLayout != 0,
            PagePadding: raw.PagePadding,
            HorizontalMargin: raw.HorizontalMargin,
            MusicMargin: raw.MusicMargin,
            ControlsPadding: raw.ControlsPadding,
            CardMargin: raw.CardMargin,
            SubtitleSideMargin: raw.SubtitleSideMargin);
    }

    public static double DetailArtworkSize(double contentWidth) =>
        RiseCoreNative.DetailArtworkSize(contentWidth);
}
