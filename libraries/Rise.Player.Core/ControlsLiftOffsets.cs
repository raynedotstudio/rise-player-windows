using System;

namespace Rise.App.Player;

// Vertical offsets that lift floating cards clear of the revealed transport controls.
public static class ControlsLiftOffsets
{
    // Compact track card sits above the controls when they are revealed.
    public static double CompactCard(bool revealed, double controlsHeight, double liftGap) =>
        revealed ? -(controlsHeight + liftGap) : 0;

    // Music artwork nudges up by half the seek slider when the controls are revealed.
    public static double MusicCard(bool revealed, double seekSliderHeight) =>
        revealed ? -(seekSliderHeight * 0.5) : 0;

    // Animate only when the target moved by more than half a device-independent pixel, so tiny layout jitter does not restart animations.
    public static bool ShouldAnimate(double target, double last) =>
        double.IsNaN(last) || Math.Abs(target - last) > 0.5;
}
