using Rise.Library.Native;

namespace Rise.App.Player;

// Works out the displayed aspect ratio of a video from mpv's dimensions and rotation.
// Delegates calculation to the native Rust core (`rise_core`).
public static class VideoAspectRules
{
    public static double Resolve(double width, double height, double rotation, double reportedAspect) =>
        RiseCoreNative.ResolveVideoAspect(width, height, rotation, reportedAspect);
}
