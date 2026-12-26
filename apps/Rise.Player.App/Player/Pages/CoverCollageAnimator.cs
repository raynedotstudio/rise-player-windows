using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

/// <summary>
/// Brings a cover collage made by <see cref="CoverCollage.Fill"/> slowly to life: every few seconds one tile flips over
/// to another cover, or two neighbouring tiles slide past each other and trade places, while the whole grid drifts in a
/// slow zoom. It runs only while the grid is loaded, and not at all when Windows animations are turned off.
/// </summary>
internal sealed class CoverCollageAnimator
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2.6);
    private static readonly TimeSpan FlipHalf = TimeSpan.FromMilliseconds(320);
    private static readonly TimeSpan TradeDuration = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan DriftPeriod = TimeSpan.FromSeconds(48);
    private const float DriftScale = 1.06f;
    // One move in this many trades places; the rest flip.
    private const int TradeOdds = 3;

    private readonly Grid grid;
    private readonly IReadOnlyList<ImageSource> covers;
    private readonly Random random = new();
    private readonly DispatcherQueueTimer timer;
    private readonly Compositor compositor;
    private readonly HashSet<Image> flipped = new();
    private readonly HashSet<Image> traded = new();
    private bool moving;
    private bool stopped;

    private CoverCollageAnimator(Grid grid, IReadOnlyList<ImageSource> covers)
    {
        this.grid = grid;
        this.covers = covers;
        compositor = ElementCompositionPreview.GetElementVisual(grid).Compositor;
        timer = grid.DispatcherQueue.CreateTimer();
        timer.Interval = Interval;
        timer.Tick += (_, _) => Step();
        grid.Loaded += OnLoaded;
        grid.Unloaded += OnUnloaded;
        grid.SizeChanged += OnSizeChanged;
    }

    /// <summary>Starts animating <paramref name="grid"/>, or returns null when there is nothing to animate or motion is off.</summary>
    internal static CoverCollageAnimator? Start(Grid grid, IReadOnlyList<ImageSource> covers)
    {
        if (covers.Count < 2 || grid.Children.Count < 2 || !Motion.IsOn) return null;
        var animator = new CoverCollageAnimator(grid, covers);
        if (grid.IsLoaded) animator.Resume();
        return animator;
    }

    /// <summary>Stops for good and puts every tile back as it was laid out.</summary>
    internal void Stop()
    {
        stopped = true;
        grid.Loaded -= OnLoaded;
        grid.Unloaded -= OnUnloaded;
        grid.SizeChanged -= OnSizeChanged;
        Pause();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => Resume();

    private void OnUnloaded(object sender, RoutedEventArgs e) => Pause();

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => StartDrift();

    private void Resume()
    {
        if (stopped) return;
        StartDrift();
        timer.Start();
    }

    private void Pause()
    {
        timer.Stop();
        moving = false;
        var gridVisual = ElementCompositionPreview.GetElementVisual(grid);
        gridVisual.StopAnimation("Scale");
        gridVisual.Scale = Vector3.One;
        // Only tiles this animator moved are reset: Translation can only be touched on a tile that has it enabled, and the
        // grid may already hold new tiles from a later Fill.
        foreach (var tile in flipped)
        {
            var visual = ElementCompositionPreview.GetElementVisual(tile);
            visual.StopAnimation("RotationAngleInDegrees");
            visual.RotationAngleInDegrees = 0;
        }
        foreach (var tile in traded)
        {
            var visual = ElementCompositionPreview.GetElementVisual(tile);
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
        }
        flipped.Clear();
        traded.Clear();
    }

    // The grid swells and settles back over a long period, around its top centre, so no edge ever comes into view.
    private void StartDrift()
    {
        if (stopped) return;
        var visual = ElementCompositionPreview.GetElementVisual(grid);
        visual.CenterPoint = new Vector3((float)grid.ActualWidth / 2, 0, 0);
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0), new Vector2(0.55f, 1));
        var drift = compositor.CreateVector3KeyFrameAnimation();
        drift.InsertKeyFrame(0, Vector3.One);
        drift.InsertKeyFrame(0.5f, new Vector3(DriftScale, DriftScale, 1), easing);
        drift.InsertKeyFrame(1, Vector3.One, easing);
        drift.Duration = DriftPeriod;
        drift.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("Scale", drift);
    }

    private Image[] Tiles() => grid.Children.OfType<Image>().ToArray();

    private void Step()
    {
        if (moving) return;
        var tiles = Tiles();
        if (tiles.Length < 2) return;
        var first = random.Next(tiles.Length);
        if (random.Next(TradeOdds) == 0 && Neighbour(first, tiles.Length) is { } second) Trade(tiles[first], tiles[second]);
        else Flip(tiles[first], tiles);
    }

    // A tile beside or below the given one, when there is one.
    private int? Neighbour(int index, int count)
    {
        var columns = Math.Max(1, grid.ColumnDefinitions.Count);
        var options = new List<int>(2);
        if ((index + 1) % columns != 0 && index + 1 < count) options.Add(index + 1);
        if (index + columns < count) options.Add(index + columns);
        return options.Count == 0 ? null : options[random.Next(options.Count)];
    }

    // Turns the tile edge-on, puts a different cover on it, and turns it back. A cover not on show is preferred.
    private void Flip(Image tile, Image[] tiles)
    {
        var shown = tiles.Select(t => t.Source).ToHashSet();
        var unseen = covers.Where(cover => !shown.Contains(cover)).ToArray();
        var choices = unseen.Length > 0 ? unseen : covers.Where(cover => cover != tile.Source).ToArray();
        if (choices.Length == 0) return;
        var next = choices[random.Next(choices.Length)];

        moving = true;
        flipped.Add(tile);
        var visual = ElementCompositionPreview.GetElementVisual(tile);
        visual.CenterPoint = new Vector3((float)tile.ActualWidth / 2, (float)tile.ActualHeight / 2, 0);
        visual.RotationAxis = Vector3.UnitY;
        var easeIn = compositor.CreateCubicBezierEasingFunction(new Vector2(0.55f, 0), new Vector2(1, 0.45f));
        var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0, 0.55f), new Vector2(0.45f, 1));

        var close = compositor.CreateScalarKeyFrameAnimation();
        close.InsertKeyFrame(1, 90, easeIn);
        close.Duration = FlipHalf;
        Run(visual, "RotationAngleInDegrees", close, () =>
        {
            tile.Source = next;
            var open = compositor.CreateScalarKeyFrameAnimation();
            open.InsertKeyFrame(0, -90);
            open.InsertKeyFrame(1, 0, easeOut);
            open.Duration = FlipHalf;
            Run(visual, "RotationAngleInDegrees", open, () => moving = false);
        });
    }

    // Slides two neighbouring tiles into each other's place, then trades their covers and puts the tiles back unseen.
    private void Trade(Image first, Image second)
    {
        var offset = second.TransformToVisual(first).TransformPoint(default);
        var delta = new Vector3((float)offset.X, (float)offset.Y, 0);
        var firstVisual = ElementCompositionPreview.GetElementVisual(first);
        var secondVisual = ElementCompositionPreview.GetElementVisual(second);
        ElementCompositionPreview.SetIsTranslationEnabled(first, true);
        ElementCompositionPreview.SetIsTranslationEnabled(second, true);
        traded.Add(first);
        traded.Add(second);
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.65f, 0), new Vector2(0.35f, 1));

        moving = true;
        var pending = 2;
        void Settle()
        {
            if (--pending > 0) return;
            (first.Source, second.Source) = (second.Source, first.Source);
            firstVisual.Properties.InsertVector3("Translation", Vector3.Zero);
            secondVisual.Properties.InsertVector3("Translation", Vector3.Zero);
            moving = false;
        }
        Run(firstVisual, "Translation", Slide(delta, easing), Settle);
        Run(secondVisual, "Translation", Slide(-delta, easing), Settle);
    }

    private Vector3KeyFrameAnimation Slide(Vector3 to, CompositionEasingFunction easing)
    {
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(1, to, easing);
        slide.Duration = TradeDuration;
        return slide;
    }

    // Runs one animation and calls back on the UI thread when it ends, unless the animator was paused meanwhile.
    private void Run(Visual visual, string property, CompositionAnimation animation, Action completed)
    {
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        visual.StartAnimation(property, animation);
        batch.End();
        batch.Completed += (_, _) =>
        {
            if (moving && !stopped && timer.IsRunning) completed();
        };
    }
}
