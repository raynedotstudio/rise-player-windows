using Rise.Library.Native;

namespace Rise.App.Player;

public enum ControlsSurfaceAction
{
    Keep,
    Reveal,
    Hide,
    None,
    Collapse,
}

public static class ControlsSurfaceRules
{
    public static ControlsSurfaceAction Decide(bool hasMedia, bool reveal, bool surfaceVisible, bool hiding) =>
        (ControlsSurfaceAction)RiseCoreNative.DecideControlsSurface(hasMedia, reveal, surfaceVisible, hiding);
}
