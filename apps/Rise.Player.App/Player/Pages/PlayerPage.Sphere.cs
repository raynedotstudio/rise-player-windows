using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Controls;
using Windows.System;
using Place = Windows.Foundation.Point;

namespace Rise.App.Player;

// Looking around a 360° video: dragging turns, and so do two fingers on a touchpad or the wheel.
// A pinch zooms, and Ctrl with the wheel. An ordinary video ignores all of it.
public sealed partial class PlayerPage
{
    // Moves shorter than this are a click by an unsteady hand.
    private const double ClickSlack = 4;
    // How long the picture would go on at the speed it was let go of.
    private const double ThrowSeconds = 0.18;
    // One click of a mouse wheel. A touchpad sends many smaller steps.
    private const double WheelStep = 120;
    // How far the picture moves for each unit of the wheel, in pixels.
    private const double WheelReach = 0.8;
    private const double WheelZoom = 1.15;

    // Every finger or button that holds the picture, and where it is.
    private readonly Dictionary<uint, Place> holds = new();
    private bool hasLookedAround;
    private Place pressedAt;
    private Place speed;
    private long movedAt;
    private bool isGliding;
    private long glidedAt;

    private void WatchViewGestures()
    {
        VideoArea.PointerPressed += OnViewPressed;
        VideoArea.PointerMoved += OnViewMoved;
        VideoArea.PointerReleased += OnViewReleased;
        VideoArea.PointerCanceled += OnViewLost;
        VideoArea.PointerCaptureLost += OnViewLost;
        VideoArea.PointerWheelChanged += OnViewWheel;
        ViewModel.ViewGliding += (_, _) => StartGliding();
    }

    private void OnViewPressed(object sender, PointerRoutedEventArgs args)
    {
        if (holds.Count == 0) hasLookedAround = false;
        var point = args.GetCurrentPoint(VideoArea);
        if (!ViewModel.IsSphericalVideo || !point.Properties.IsLeftButtonPressed) return;
        // Taking hold stops a picture that still glides.
        ViewModel.DragView(0, 0, VideoArea.ActualWidth);
        holds[args.Pointer.PointerId] = point.Position;
        pressedAt = point.Position;
        speed = default;
        movedAt = Stopwatch.GetTimestamp();
        VideoArea.CapturePointer(args.Pointer);
        ShowHand();
    }

    private void OnViewMoved(object sender, PointerRoutedEventArgs args)
    {
        if (!holds.TryGetValue(args.Pointer.PointerId, out var from)) return;
        var to = args.GetCurrentPoint(VideoArea).Position;
        if (!hasLookedAround)
        {
            if (Apart(pressedAt, to) < ClickSlack) return;
            hasLookedAround = true;
        }
        if (holds.Count == 2)
        {
            Place other = default;
            foreach (var (id, place) in holds) if (id != args.Pointer.PointerId) other = place;
            var before = Apart(from, other);
            if (before > 1) ViewModel.PinchView(Apart(to, other) / before);
        }
        // Each of two fingers moves the picture by half.
        var (across, down) = ((to.X - from.X) / holds.Count, (to.Y - from.Y) / holds.Count);
        holds[args.Pointer.PointerId] = to;
        ViewModel.DragView(across, down, VideoArea.ActualWidth);

        var seconds = Math.Max(Stopwatch.GetElapsedTime(movedAt).TotalSeconds, 0.001);
        movedAt = Stopwatch.GetTimestamp();
        // Evened out, as a mouse reports its moves in uneven steps.
        speed = new Place(speed.X * 0.6 + across / seconds * 0.4, speed.Y * 0.6 + down / seconds * 0.4);
        args.Handled = true;
    }

    private void OnViewReleased(object sender, PointerRoutedEventArgs args)
    {
        if (!holds.Remove(args.Pointer.PointerId)) return;
        VideoArea.ReleasePointerCapture(args.Pointer);
        ShowHand();
        // A pointer that was held still before it was let go of throws nothing.
        if (holds.Count == 0 && hasLookedAround && Stopwatch.GetElapsedTime(movedAt).TotalSeconds < 0.05)
            ViewModel.ThrowView(speed.X * ThrowSeconds, speed.Y * ThrowSeconds, VideoArea.ActualWidth);
    }

    private void OnViewLost(object sender, PointerRoutedEventArgs args)
    {
        if (holds.Remove(args.Pointer.PointerId)) ShowHand();
    }

    // An open hand over a 360° video, which closes while it holds the picture.
    private void ShowHand() => VideoArea.Cursor =
        !ViewModel.IsSphericalVideo ? null : holds.Count > 0 ? HandCursor.Closed : HandCursor.Open;

    private void OnViewWheel(object sender, PointerRoutedEventArgs args)
    {
        if (!ViewModel.IsSphericalVideo) return;
        args.Handled = true;
        var properties = args.GetCurrentPoint(VideoArea).Properties;
        double delta = properties.MouseWheelDelta;
        var isStep = Math.Abs(delta) >= WheelStep;
        // Windows sends a pinch on a touchpad as the wheel with Ctrl.
        if (args.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
        {
            if (isStep) ViewModel.WidenView(delta / -WheelStep * 8);
            else ViewModel.PinchView(Math.Pow(WheelZoom, delta / WheelStep));
            return;
        }
        var isAcross = properties.IsHorizontalMouseWheel;
        if (!isAcross && args.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) (isAcross, delta) = (true, -delta);
        // The picture goes with the fingers, as a page does.
        var (across, down) = isAcross ? (-delta * WheelReach, 0.0) : (0.0, delta * WheelReach);
        if (isStep) ViewModel.ScrollView(across, down, VideoArea.ActualWidth);
        else ViewModel.DragView(across, down, VideoArea.ActualWidth);
    }

    private static double Apart(Place a, Place b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // Frames are only asked for while something moves, as asking keeps the whole window drawing.
    private void StartGliding()
    {
        if (isGliding) return;
        isGliding = true;
        glidedAt = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnGlideFrame;
    }

    private void OnGlideFrame(object? sender, object args)
    {
        var seconds = Stopwatch.GetElapsedTime(glidedAt).TotalSeconds;
        glidedAt = Stopwatch.GetTimestamp();
        if (ViewModel.GlideView(seconds)) return;
        isGliding = false;
        CompositionTarget.Rendering -= OnGlideFrame;
    }
}
