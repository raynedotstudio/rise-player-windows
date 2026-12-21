using Rise.Library.Native;

namespace Rise.App.Player;

public static class ControlsLiftOffsets
{
    public static double CompactCard(bool revealed, double controlsHeight, double liftGap) =>
        RiseCoreNative.ControlsLiftCompactCard(revealed, controlsHeight, liftGap);

    public static double MusicCard(bool revealed, double seekSliderHeight) =>
        RiseCoreNative.ControlsLiftMusicCard(revealed, seekSliderHeight);

    public static bool ShouldAnimate(double target, double last) =>
        RiseCoreNative.ControlsLiftShouldAnimate(target, last);
}
