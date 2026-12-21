using Rise.Library.Native;

namespace Rise.App.Player;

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
    public static bool ShouldReveal(ControlsRevealInput input) =>
        RiseCoreNative.ShouldRevealControls(new RiseCoreNative.RiseControlsRevealInputStruct
        {
            HasMedia = input.HasMedia ? (byte)1 : (byte)0,
            IsPlaying = input.IsPlaying ? (byte)1 : (byte)0,
            ControlsShowWhenPaused = input.ControlsShowWhenPaused ? (byte)1 : (byte)0,
            PointerInside = input.PointerInside ? (byte)1 : (byte)0,
            Leaving = input.Leaving ? (byte)1 : (byte)0,
            Active = input.Active ? (byte)1 : (byte)0,
            KeyboardControls = input.KeyboardControls ? (byte)1 : (byte)0,
            TouchControls = input.TouchControls ? (byte)1 : (byte)0,
            KeyboardFocus = input.KeyboardFocus ? (byte)1 : (byte)0,
            OpenFlyouts = input.OpenFlyouts,
            Scrubbing = input.Scrubbing ? (byte)1 : (byte)0,
            ShowProperties = input.ShowProperties ? (byte)1 : (byte)0,
            IsBusy = input.IsBusy ? (byte)1 : (byte)0,
            HasError = input.HasError ? (byte)1 : (byte)0,
        });
}
