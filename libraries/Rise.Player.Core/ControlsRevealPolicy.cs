using System;

namespace Rise.App.Player;

// Decides whether the video transport controls should be shown, from plain playback and input state.
public readonly record struct ControlsRevealInput(
    bool HasMedia,
    bool IsPlaying,
    bool ControlsShowWhenPaused,
    bool PointerInside,
    bool Leaving,
    bool Active,
    bool KeyboardControls,
    bool TouchControls,
    bool KeyboardFocus,
    int OpenFlyouts,
    bool Scrubbing,
    bool ShowProperties,
    bool IsBusy,
    bool HasError);

public static class ControlsRevealPolicy
{
    public static bool ShouldReveal(ControlsRevealInput input)
    {
        if (!input.HasMedia) return true;
        if (input.ControlsShowWhenPaused && !input.IsPlaying) return true;
        if (input.Active && input.PointerInside) return true;
        if (input.Leaving) return true;
        if (input.Active && (input.KeyboardControls || input.TouchControls)) return true;
        return input.KeyboardFocus || input.OpenFlyouts > 0 || input.Scrubbing
            || input.ShowProperties || input.IsBusy || input.HasError;
    }
}
