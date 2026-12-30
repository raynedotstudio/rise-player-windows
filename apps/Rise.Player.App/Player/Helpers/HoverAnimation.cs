using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using Windows.UI.ViewManagement;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

internal static class HoverAnimation
{
    // Creating this is slow enough to delay the animations that ask it.
    private static readonly UISettings system = new();

    private sealed class State { internal Storyboard? Storyboard; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, State> states = new();

    internal static void FadeIn(UIElement element) => Fade(element, true);
    internal static void FadeOut(UIElement element, Action? completed = null) => Fade(element, false, completed);
    internal static void SlideIn(UIElement element) => Slide(element, true);
    internal static void SlideOut(UIElement element, Action completed) => Slide(element, false, completed);
    internal static void SlideInX(UIElement element) => SlideX(element);

    internal static void AnimateY(UIElement element, double toY, int milliseconds = 220)
    {
        var state = states.GetOrCreateValue(element);
        if (element.RenderTransform is CompositeTransform ct)
        {
            var fromCt = ct.TranslateY;
            if (Math.Abs(fromCt - toY) < 0.5) { ct.TranslateY = toY; return; }
            state.Storyboard?.Stop();
            ct.TranslateY = toY;
            Run(element, ct, "TranslateY", fromCt, toY, milliseconds, null);
            return;
        }
        var transform = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        var from = transform.Y;
        if (Math.Abs(from - toY) < 0.5)
        {
            transform.Y = toY;
            element.RenderTransform = transform;
            return;
        }
        state.Storyboard?.Stop();
        element.RenderTransform = transform;
        transform.Y = toY;
        Run(element, transform, "Y", from, toY, milliseconds, null);
    }

    /// <summary>Fades from what is on screen now.</summary>
    internal static void FadeTo(UIElement element, double opacity, int milliseconds)
    {
        var state = states.GetOrCreateValue(element);
        var from = element.Opacity;
        state.Storyboard?.Stop();
        element.Opacity = opacity;
        Run(element, element, "Opacity", from, opacity, milliseconds, null);
    }

    private static void Fade(UIElement element, bool show, Action? completed = null)
    {
        var state = states.GetOrCreateValue(element);
        var from = state.Storyboard != null ? element.Opacity : show ? 0 : element.Opacity;
        state.Storyboard?.Stop();
        element.Opacity = show ? 1 : 0;
        Run(element, element, "Opacity", from, show ? 1 : 0, 180, completed);
    }

    private static void Slide(UIElement element, bool show, Action? completed = null)
    {
        var state = states.GetOrCreateValue(element);
        var transform = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        var from = state.Storyboard != null ? transform.Y : show ? 12 : transform.Y;
        var opacityFrom = state.Storyboard != null ? element.Opacity : show ? 0 : element.Opacity;
        state.Storyboard?.Stop();
        element.RenderTransform = transform;
        transform.Y = show ? 0 : 12;
        element.Opacity = show ? 1 : 0;
        Run(element, transform, "Y", from, show ? 0 : 12, 220, completed, opacityFrom, show ? 1 : 0);
    }

    private static void SlideX(UIElement element)
    {
        var state = states.GetOrCreateValue(element);
        var transform = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        state.Storyboard?.Stop();
        element.RenderTransform = transform;
        transform.X = 0;
        element.Opacity = 1;
        Run(element, transform, "X", 18, 0, 220, null, 0, 1);
    }

    private static void Run(UIElement owner, DependencyObject target, string property, double from, double to, int milliseconds, Action? completed,
        double? opacityFrom = null, double opacityTo = 1)
    {
        var state = states.GetOrCreateValue(owner);
        state.Storyboard = null;
        if (!Motion.IsOn) { completed?.Invoke(); return; }
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromMilliseconds(milliseconds),
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        if (opacityFrom.HasValue)
        {
            var fade = new DoubleAnimation
            {
                From = opacityFrom.Value, To = opacityTo, Duration = TimeSpan.FromMilliseconds(milliseconds),
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(fade, owner);
            Storyboard.SetTargetProperty(fade, "Opacity");
            storyboard.Children.Add(fade);
        }
        state.Storyboard = storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (state.Storyboard != storyboard) return;
            state.Storyboard = null;
            completed?.Invoke();
        };
        storyboard.Play();
    }
}
