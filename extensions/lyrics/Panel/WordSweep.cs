using System;
using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Rise.Lyrics;

/// <summary>
/// Sweeps the sung colour across a word, in the word's own shape, laid over the word itself. Once set off it is drawn by
/// Windows' compositor alone, so it stays smooth when the app is busy and costs the app nothing per frame.
/// </summary>
internal sealed class WordSweep(Windows.UI.Color colour, double softEdge)
{
    // How far the sweep may stray from the song before it is set off again.
    private const double DriftMs = 60;
    private const double PlacesPerSecond = 30;

    private TextBlock? block;
    private SpriteVisual? light;
    private CompositionMaskBrush? shape;
    private CompositionLinearGradientBrush? gradient;
    private double startedAtMs;
    private long startedAt;
    private bool isMoving;

    /// <summary>Whether <paramref name="word"/> has been laid out and is still on a page. Its shape cannot be read otherwise.</summary>
    internal static bool CanSweep(TextBlock word) => word.IsLoaded && word.ActualWidth > 0;

    /// <summary>Has the sweep be where the song is, and move on with it while it plays.</summary>
    internal void Follow(TextBlock word, TimedWord timing, double positionMs, bool isPlaying)
    {
        if (!CanSweep(word)) return;
        if (block == word && isMoving == isPlaying && Math.Abs(PositionMs - positionMs) < DriftMs) return;
        if (block != word)
        {
            Stop();
            Show(word);
        }
        startedAtMs = positionMs;
        startedAt = Stopwatch.GetTimestamp();
        isMoving = isPlaying;

        var length = Math.Max(1, timing.EndMs - timing.StartMs);
        var from = Edge((positionMs - timing.StartMs) / length);
        var left = TimeSpan.FromMilliseconds(Math.Max(1, timing.EndMs - positionMs));
        Move(nameof(CompositionLinearGradientBrush.StartPoint), from - softEdge, Edge(1) - softEdge, left);
        Move(nameof(CompositionLinearGradientBrush.EndPoint), from + softEdge, Edge(1) + softEdge, left);
    }

    internal void Stop()
    {
        if (block is not null) ElementCompositionPreview.SetElementChildVisual(block, null);
        block = null;
        // WinUI takes the light off the word only when it next draws, and a light that is disposed by then ends the app.
        // So it is emptied and left to the garbage collector.
        if (light is not null) light.Brush = null;
        shape?.Dispose();
        gradient?.Dispose();
        light = null;
        shape = null;
        gradient = null;
    }

    private double PositionMs => startedAtMs + (isMoving ? Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds : 0);

    // From just left of the word to just right of it.
    private double Edge(double progress) => -softEdge + (Math.Clamp(progress, 0, 1) * (1 + (2 * softEdge)));

    private void Show(TextBlock word)
    {
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        gradient = compositor.CreateLinearGradientBrush();
        gradient.ColorStops.Add(compositor.CreateColorGradientStop(0, colour));
        gradient.ColorStops.Add(compositor.CreateColorGradientStop(1, Windows.UI.Color.FromArgb(0, colour.R, colour.G, colour.B)));
        shape = compositor.CreateMaskBrush();
        // The block keeps this brush and hands it out again, so it is not ours to dispose.
        shape.Mask = word.GetAlphaMask();
        shape.Source = gradient;
        light = compositor.CreateSpriteVisual();
        light.Brush = shape;
        light.Size = new Vector2((float)word.ActualWidth, (float)word.ActualHeight);
        ElementCompositionPreview.SetElementChildVisual(word, light);
        block = word;
    }

    private void Move(string point, double from, double to, TimeSpan time)
    {
        if (gradient is null) return;
        gradient.StopAnimation(point);
        var start = new Vector2((float)from, 0);
        if (point == nameof(CompositionLinearGradientBrush.StartPoint)) gradient.StartPoint = start;
        else gradient.EndPoint = start;
        if (!isMoving) return;
        using var move = gradient.Compositor.CreateVector2KeyFrameAnimation();
        // Windows draws the panel again for each place the edge has been, on a fast screen far more often than such a soft
        // edge needs.
        using var steady = gradient.Compositor.CreateStepEasingFunction(Math.Max(1, (int)Math.Round(time.TotalSeconds * PlacesPerSecond)));
        move.InsertKeyFrame(0, start);
        move.InsertKeyFrame(1, new Vector2((float)to, 0), steady);
        move.Duration = time;
        gradient.StartAnimation(point, move);
    }
}
