namespace Rise.App.Player;

public enum MusicInfoPlacement
{
    Beside,
    Below,
    ArtworkOnly
}

public readonly record struct MusicNowPlayingLayoutResult(
    MusicInfoPlacement Placement,
    double ArtworkSize,
    double InfoMaxWidth,
    double ColumnSpacing,
    double RowSpacing);

// Decides how the now-playing artwork and track info share the left area of the window.
public static class MusicNowPlayingLayout
{
    private const double MinSideArtwork = 130;
    private const double MinStackedArtwork = 100;
    private const double MinArtworkOnly = 80;
    private const double SideGap = 24;
    private const double StackGap = 14;
    private const double MinInfoWidth = 220;
    private const double MinWidthForStack = 140;

    /// <param name="scale">How large the artwork may be, against its usual size.</param>
    /// <param name="wanted">Where the info should go if there is room, or null for the best place.</param>
    public static MusicNowPlayingLayoutResult Calculate(double leftAreaWidth, double availableHeight, double naturalInfoWidth, double stackedInfoHeight,
        double scale = 1, MusicInfoPlacement? wanted = null)
    {
        var desiredSideInfo = Math.Min(Math.Max(naturalInfoWidth, MinInfoWidth), Math.Max(MinInfoWidth, leftAreaWidth * 0.52));
        var canSideBySide = leftAreaWidth >= MinSideArtwork + SideGap + desiredSideInfo && availableHeight >= 150;
        var fitsBelow = availableHeight - stackedInfoHeight - StackGap >= MinStackedArtwork && leftAreaWidth >= MinWidthForStack;
        if (canSideBySide && !(wanted == MusicInfoPlacement.Below && fitsBelow))
        {
            var size = Math.Clamp(Math.Min(leftAreaWidth - desiredSideInfo - SideGap, availableHeight * 0.72), MinSideArtwork, 320 * scale);
            return new MusicNowPlayingLayoutResult(MusicInfoPlacement.Beside, size, Math.Max(120, leftAreaWidth - size - SideGap), SideGap, 0);
        }

        var remainingForArtwork = availableHeight - stackedInfoHeight - StackGap;
        if (fitsBelow)
        {
            var size = Math.Clamp(Math.Min(leftAreaWidth, remainingForArtwork), MinStackedArtwork, 260 * scale);
            return new MusicNowPlayingLayoutResult(MusicInfoPlacement.Below, size, leftAreaWidth, 0, StackGap);
        }

        var fallback = Math.Clamp(Math.Min(leftAreaWidth, availableHeight), MinArtworkOnly, 260 * scale);
        return new MusicNowPlayingLayoutResult(MusicInfoPlacement.ArtworkOnly, fallback, leftAreaWidth, 0, 0);
    }
}
