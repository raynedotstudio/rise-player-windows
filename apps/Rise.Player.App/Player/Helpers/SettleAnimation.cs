using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

/// <summary>
/// Moves things that have already been laid out from where they were to where they now belong. Layout runs once, then
/// only transforms and opacity change, which the compositor animates by itself, so it stays smooth while the app is
/// busy. Starting again part way carries on from what is on screen.
/// </summary>
internal sealed class SettleAnimation
{
    internal readonly record struct Track(DependencyObject Target, string Property, double From, double Rest);

    private const double Power = 4;
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(340);
    private static readonly UISettings System = new();

    private readonly List<Track> tracks = new();
    private Storyboard? storyboard;
    private long started;

    /// <summary>Where a property is on screen at this moment, or its resting value when nothing is moving it.</summary>
    internal double Current(DependencyObject target, string property, double rest)
    {
        if (storyboard is null) return rest;
        foreach (var track in tracks)
        {
            if (!ReferenceEquals(track.Target, target) || track.Property != property) continue;
            var progress = Math.Clamp(Stopwatch.GetElapsedTime(started) / Duration, 0, 1);
            return track.Rest + ((track.From - track.Rest) * Math.Pow(1 - progress, Power));
        }
        return rest;
    }

    /// <summary>
    /// A track that starts an element <paramref name="shift"/> to the right of its new place, plus however far it still
    /// had to go.
    /// </summary>
    internal Track ShiftX(UIElement element, double shift)
    {
        if (element.RenderTransform is CompositeTransform composite)
            return new Track(composite, nameof(CompositeTransform.TranslateX), Current(composite, nameof(CompositeTransform.TranslateX), 0) + shift, 0);
        if (element.RenderTransform is not TranslateTransform translate) element.RenderTransform = translate = new TranslateTransform();
        return new Track(translate, nameof(TranslateTransform.X), Current(translate, nameof(TranslateTransform.X), 0) + shift, 0);
    }

    /// <summary>The same as <see cref="ShiftX"/>, downwards. For elements with no transform of their own.</summary>
    internal Track ShiftY(UIElement element, double shift)
    {
        if (element.RenderTransform is not TranslateTransform translate) element.RenderTransform = translate = new TranslateTransform();
        return new Track(translate, nameof(TranslateTransform.Y), Current(translate, nameof(TranslateTransform.Y), 0) + shift, 0);
    }

    internal void Start(IReadOnlyList<Track> next, bool animate, Action? completed = null)
    {
        storyboard?.Stop();
        storyboard = null;
        tracks.Clear();
        if (!animate || !Motion.IsOn)
        {
            completed?.Invoke();
            return;
        }

        var board = new Storyboard();
        foreach (var track in next)
        {
            tracks.Add(track);
            var animation = new DoubleAnimation
            {
                From = track.From,
                To = track.Rest,
                Duration = Duration,
                EasingFunction = new PowerEase { Power = Power, EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            };
            Storyboard.SetTarget(animation, track.Target);
            Storyboard.SetTargetProperty(animation, track.Property);
            board.Children.Add(animation);
        }
        board.Completed += (_, _) =>
        {
            if (storyboard != board) return;
            storyboard = null;
            tracks.Clear();
            completed?.Invoke();
        };
        storyboard = board;
        started = Stopwatch.GetTimestamp();
        board.Play();
    }
}
