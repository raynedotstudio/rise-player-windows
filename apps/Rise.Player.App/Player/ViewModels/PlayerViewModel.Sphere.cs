using System;
using CommunityToolkit.Mvvm.ComponentModel;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// 360° and 180° videos: how the picture is laid out, and where the viewer looks.
public sealed partial class PlayerViewModel
{
    /// <summary>The layout the open video is shown with. Null shows the picture as it is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSphericalVideo))]
    public partial SphereLayout? SphereLayout { get; private set; }

    public bool IsSphericalVideo => SphereLayout is not null;

    /// <summary>Whether the open video can be looked around in, or be told that it is a 360° one.</summary>
    public bool CanLookAround => HasMedia && Properties?.IsVideo == true && Disc is null && playback is MpvPlaybackService { CanLookAround: true };

    /// <summary>The view has started to glide, so <see cref="GlideView"/> is to be called for each frame.</summary>
    internal event EventHandler? ViewGliding;

    // Where the viewer looks now, and where that glides to.
    private SphericalView? sphereView;
    private SphericalView? sphereTarget;
    // The video the layout was last set for, and what it said.
    private (string? Path, SphereLayout? Layout) sphereSource;

    internal SphericalView? ViewNow => sphereView;

    /// <summary>Shows the open video with a layout, for one that does not say it has it. Null shows it flat.</summary>
    public void SelectSphereLayout(SphereLayout? layout)
    {
        SphereLayout = layout;
        ShowView(layout is { } chosen ? SphericalView.Front(chosen) : null);
    }

    /// <summary>Moves the picture along with the pointer that holds it.</summary>
    public void DragView(double across, double down, double width) => ShowView(sphereView?.Dragged(across, down, width));

    /// <summary>Lets the picture go on a little after it was let go of. The numbers are how much further it would get.</summary>
    public void ThrowView(double across, double down, double width) => GlideTo(sphereView?.Dragged(across, down, width));

    /// <summary>Moves the picture on by a step of a wheel. Steps that come fast add up.</summary>
    public void ScrollView(double across, double down, double width) => GlideTo(sphereTarget?.Dragged(across, down, width));

    public void TurnView(double right, double up) => GlideTo(sphereTarget?.Turned(right, up));

    public void WidenView(double degrees) => GlideTo(sphereTarget?.Widened(degrees));

    /// <summary>Zooms at once, as two fingers do.</summary>
    public void PinchView(double scale)
    {
        if (sphereView is { } view && scale > 0) ShowView(view.Widened(view.Fov / scale - view.Fov));
    }

    public void ResetView()
    {
        if (SphereLayout is { } layout) GlideTo(SphericalView.Front(layout));
    }

    /// <summary>Moves the view on by some time. False once it has arrived.</summary>
    internal bool GlideView(double seconds)
    {
        if (sphereView is not { } view || sphereTarget is not { } target || view == target) return false;
        sphereView = view.Glided(target, seconds);
        DrawView();
        return sphereView != target;
    }

    private void GlideTo(SphericalView? target)
    {
        if (target is null) return;
        if (!Motion.IsOn)
        {
            ShowView(target);
            return;
        }
        sphereTarget = target;
        ViewGliding?.Invoke(this, EventArgs.Empty);
    }

    private void ShowView(SphericalView? view)
    {
        sphereView = sphereTarget = view;
        DrawView();
    }

    private void DrawView()
    {
        if (playback is MpvPlaybackService mpv) mpv.SetSphericalView(sphereView);
    }
}
