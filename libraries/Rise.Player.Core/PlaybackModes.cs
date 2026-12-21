using Rise.Library.Native;

namespace Rise.App.Player;

public enum RepeatMode
{
    Off,
    All,
    One
}

public enum VideoFitMode { Fit, Fill, Height, Width, Stretch, Original }

// The rules for cycling repeat (shared core) and video fit.
public static class PlaybackModes
{
    public static RepeatMode NextRepeat(RepeatMode current, bool queueHasMultiple) =>
        (RepeatMode)RiseRepeat.Next((byte)current, queueHasMultiple);

    // Fill and Fit are the two modes the toggle switches between (a view concern, so it stays here).
    public static VideoFitMode ToggledFit(VideoFitMode current) =>
        current == VideoFitMode.Fill ? VideoFitMode.Fit : VideoFitMode.Fill;
}
