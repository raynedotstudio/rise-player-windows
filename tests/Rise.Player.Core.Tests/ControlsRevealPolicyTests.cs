using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class ControlsRevealPolicyTests
{
    // Playing media with the pointer away and nothing open or busy: the baseline that reveals nothing.
    private static ControlsRevealInput Idle() => new(
        HasMedia: true,
        IsPlaying: true,
        ControlsShowWhenPaused: false,
        PointerInside: false,
        Leaving: false,
        Active: false,
        KeyboardControls: false,
        TouchControls: false,
        KeyboardFocus: false,
        OpenFlyouts: 0,
        Scrubbing: false,
        ShowProperties: false,
        IsBusy: false,
        HasError: false);

    [TestMethod]
    public void ShouldReveal_IsFalse_ForIdlePlayback()
    {
        Assert.IsFalse(ControlsRevealPolicy.ShouldReveal(Idle()));
    }

    [TestMethod]
    [DataRow(ControlsRevealPolicy.OnPointerLeave, 3, 0)]
    [DataRow(1, 1, 1)]
    [DataRow(2, 2, 2)]
    [DataRow(10, 10, 2)]
    public void Times_FollowTheSetting(int setting, int stays, int grace)
    {
        Assert.AreEqual(TimeSpan.FromSeconds(stays), ControlsRevealPolicy.StaysFor(setting));
        Assert.AreEqual(TimeSpan.FromSeconds(grace), ControlsRevealPolicy.LeaveGrace(setting));
    }

    [TestMethod]
    public void StaysFor_IsNull_ForNever()
    {
        Assert.IsNull(ControlsRevealPolicy.StaysFor(0));
        Assert.AreEqual(TimeSpan.FromSeconds(2), ControlsRevealPolicy.LeaveGrace(0));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhenThereIsNoMedia()
    {
        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(Idle() with { HasMedia = false }));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhenPausedAndControlsShowWhenPaused()
    {
        var input = Idle() with { IsPlaying = false, ControlsShowWhenPaused = true };

        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(input));
    }

    [TestMethod]
    public void ShouldReveal_IsFalse_WhenPausedButControlsShowWhenPausedIsOff()
    {
        var input = Idle() with { IsPlaying = false, ControlsShowWhenPaused = false };

        Assert.IsFalse(ControlsRevealPolicy.ShouldReveal(input));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhenActiveAndPointerInside()
    {
        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(Idle() with { Active = true, PointerInside = true }));
    }

    [TestMethod]
    public void ShouldReveal_IsFalse_WhenPointerInsideButNotActive()
    {
        Assert.IsFalse(ControlsRevealPolicy.ShouldReveal(Idle() with { Active = false, PointerInside = true }));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhileLeaving()
    {
        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(Idle() with { Leaving = true }));
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void ShouldReveal_IsTrue_WhenActiveWithKeyboardOrTouchControls(bool keyboard, bool touch)
    {
        var input = Idle() with { Active = true, KeyboardControls = keyboard, TouchControls = touch };

        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(input));
    }

    [TestMethod]
    public void ShouldReveal_IsFalse_WithKeyboardControlsButNotActive()
    {
        Assert.IsFalse(ControlsRevealPolicy.ShouldReveal(Idle() with { KeyboardControls = true }));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhenKeyboardFocused()
    {
        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(Idle() with { KeyboardFocus = true }));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhenScrubbing()
    {
        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(Idle() with { Scrubbing = true }));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhenShowingProperties()
    {
        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(Idle() with { ShowProperties = true }));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhenBusy()
    {
        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(Idle() with { IsBusy = true }));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhenErrorShown()
    {
        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(Idle() with { HasError = true }));
    }

    [TestMethod]
    public void ShouldReveal_IsTrue_WhenFlyoutIsOpen()
    {
        Assert.IsTrue(ControlsRevealPolicy.ShouldReveal(Idle() with { OpenFlyouts = 1 }));
    }
}
