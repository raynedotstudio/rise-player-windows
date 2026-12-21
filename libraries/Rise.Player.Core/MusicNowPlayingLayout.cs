using Rise.Library.Native;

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

public static class MusicNowPlayingLayout
{
    public static MusicNowPlayingLayoutResult Calculate(double leftAreaWidth, double availableHeight, double naturalInfoWidth, double stackedInfoHeight)
    {
        var r = RiseCoreNative.CalculateMusicNowPlayingLayout(leftAreaWidth, availableHeight, naturalInfoWidth, stackedInfoHeight);
        return new MusicNowPlayingLayoutResult(
            (MusicInfoPlacement)r.Placement,
            r.ArtworkSize,
            r.InfoMaxWidth,
            r.ColumnSpacing,
            r.RowSpacing);
    }
}
