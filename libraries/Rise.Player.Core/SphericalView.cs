using System;
using Rise.Library.Native;

namespace Rise.App.Player;

// The 360° camera: look direction (yaw and pitch) and field of view, all in degrees.
public sealed record SphericalView(double Yaw, double Pitch, double Fov)
{
    internal const double MinFov = 30;
    internal const double MaxFov = 120;
    internal const double DefaultFov = 90;

    internal static SphericalView Default { get; } = new(0, 0, DefaultFov);

    internal SphericalView Look(double yawDegrees, double pitchDegrees)
    {
        var next = RiseCoreNative.SphericalViewLook(
            new RiseCoreNative.RiseSphericalViewStateStruct { Yaw = Yaw, Pitch = Pitch, Fov = Fov },
            yawDegrees,
            pitchDegrees);
        return new SphericalView(next.Yaw, next.Pitch, next.Fov);
    }

    internal SphericalView Zoom(double fovDegrees)
    {
        var next = RiseCoreNative.SphericalViewZoom(
            new RiseCoreNative.RiseSphericalViewStateStruct { Yaw = Yaw, Pitch = Pitch, Fov = Fov },
            fovDegrees);
        return new SphericalView(next.Yaw, next.Pitch, next.Fov);
    }

    // Options for the bundled mpv360 shader, which takes radians.
    internal string ToMpvShaderOptions() => FormattableString.Invariant(
        $"mpv360/fov={Radians(Fov):F6},mpv360/yaw={Radians(Yaw):F6},mpv360/pitch={Radians(Pitch):F6},mpv360/roll=0,mpv360/input_projection=0,mpv360/eye=0,mpv360/sampling=0");

    private static double Radians(double degrees) => degrees * Math.PI / 180;
}
