using Rise.Library.Native;

namespace Rise.App.Player;

public enum RepeatMode
{
    Off,
    All,
    One
}

public enum VideoFitMode { Fit, Fill, Height, Width, Stretch, Original }

// The rules for cycling repeat and video fit, delegated to the native Rust core (`rise_core`).
public static class PlaybackModes
{
    public static RepeatMode NextRepeat(RepeatMode current, bool queueHasMultiple) =>
        (RepeatMode)RiseCoreNative.NextRepeatMode((byte)current, queueHasMultiple);

    public static VideoFitMode ToggledFit(VideoFitMode current) =>
        (VideoFitMode)RiseCoreNative.ToggledFitMode((byte)current);
}
