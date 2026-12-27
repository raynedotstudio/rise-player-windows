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
    /// <summary>The setting for controls that go as soon as the pointer leaves the window.</summary>
    public const int OnPointerLeave = -1;

    private static readonly TimeSpan Usual = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan LongestGrace = TimeSpan.FromSeconds(2);

    /// <summary>How long they stay after the last interaction, or null for always.</summary>
    public static TimeSpan? StaysFor(int seconds) => seconds switch
    {
        0 => null,
        // With no time at all they could never be reached, so a pointer resting in the window gets the usual time.
        < 0 => Usual,
        _ => TimeSpan.FromSeconds(seconds),
    };

    /// <summary>How long they stay after the pointer has left the window.</summary>
    public static TimeSpan LeaveGrace(int seconds) => seconds switch
    {
        0 => LongestGrace,
        < 0 => TimeSpan.Zero,
        _ => TimeSpan.FromSeconds(Math.Min(seconds, LongestGrace.TotalSeconds)),
    };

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
