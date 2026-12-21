using Rise.Library.Native;

namespace Rise.App.Player;

// Converts a pointer drag over the video surface into look-around angles, in degrees.
public static class SphericalDrag
{
    public static (double Yaw, double Pitch) Delta(double fov, double fromX, double fromY, double toX, double toY, double surfaceWidth, double surfaceHeight) =>
        RiseCoreNative.SphericalDragDelta(fov, fromX, fromY, toX, toY, surfaceWidth, surfaceHeight);
}
