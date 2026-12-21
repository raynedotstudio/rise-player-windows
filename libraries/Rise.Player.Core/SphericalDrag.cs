namespace Rise.App.Player;

// Converts a pointer drag over the video surface into look-around angles, in degrees.
public static class SphericalDrag
{
    public static (double Yaw, double Pitch) Delta(double fov, double fromX, double fromY, double toX, double toY, double surfaceWidth, double surfaceHeight)
    {
        var yaw = -(toX - fromX) * fov / Math.Max(1, surfaceWidth);
        var pitch = (toY - fromY) * fov / Math.Max(1, surfaceHeight);
        return (yaw, pitch);
    }
}
