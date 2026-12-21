namespace Rise.App.Player;

public enum ControlsSurfaceAction
{
    // Surface is already shown and not fading out; only refresh its state.
    Keep,

    // Slide and fade the surface in.
    Reveal,

    // Slide and fade the surface out, then collapse it.
    Hide,

    // Surface is still sliding out; wait for that animation to finish.
    None,

    // Collapse immediately with no animation.
    Collapse,
}

// Chooses how the video controls surface should change, from the reveal decision and its current state.
public static class ControlsSurfaceRules
{
    public static ControlsSurfaceAction Decide(bool hasMedia, bool reveal, bool surfaceVisible, bool hiding)
    {
        if (hasMedia && reveal)
        {
            return surfaceVisible && !hiding ? ControlsSurfaceAction.Keep : ControlsSurfaceAction.Reveal;
        }

        if (hasMedia && surfaceVisible)
        {
            return hiding ? ControlsSurfaceAction.None : ControlsSurfaceAction.Hide;
        }

        return ControlsSurfaceAction.Collapse;
    }
}
