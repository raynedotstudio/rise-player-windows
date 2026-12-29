using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Rise.App.Player.Controls;

/// <summary>
/// Bars that go up and down like a sound meter, as the mark of the song that plays. The compositor moves them, so they
/// ask nothing of the thread the app runs on, and they only move while they are shown.
/// </summary>
public sealed partial class PlayingBars : StackPanel
{
    private const float Resting = 0.35f;

    // How high each bar is through its loop. The loops are of different lengths, so that the bars never look in step.
    private static readonly (double Seconds, float[] Heights)[] Loops =
    [
        (1.3, [0.45f, 0.95f, 0.6f, 0.8f, 0.4f, 0.45f]),
        (1.1, [0.8f, 0.4f, 1f, 0.55f, 0.9f, 0.8f]),
        (1.5, [0.55f, 0.85f, 0.35f, 0.75f, 1f, 0.55f]),
    ];

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(PlayingBars), new PropertyMetadata(null, (d, _) => ((PlayingBars)d).Paint()));

    public static readonly DependencyProperty IsRunningProperty = DependencyProperty.Register(
        nameof(IsRunning), typeof(bool), typeof(PlayingBars), new PropertyMetadata(false, (d, _) => ((PlayingBars)d).Move()));

    private readonly Rectangle[] bars = new Rectangle[Loops.Length];
    private bool isMoving;

    public PlayingBars()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 2;
        for (var i = 0; i < bars.Length; i++)
        {
            bars[i] = new Rectangle { Width = 3, RadiusX = 1.5, RadiusY = 1.5 };
            Children.Add(bars[i]);
        }
        SizeChanged += (_, _) => Centre();
        Loaded += (_, _) => Move();
        Unloaded += (_, _) => Move();
        foreach (var bar in bars) ElementCompositionPreview.GetElementVisual(bar).Scale = new Vector3(1, Resting, 1);
    }

    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>Whether the song is playing, rather than paused.</summary>
    public bool IsRunning
    {
        get => (bool)GetValue(IsRunningProperty);
        set => SetValue(IsRunningProperty, value);
    }

    private void Paint()
    {
        foreach (var bar in bars) bar.Fill = Fill;
    }

    private void Centre()
    {
        foreach (var bar in bars) ElementCompositionPreview.GetElementVisual(bar).CenterPoint = new Vector3(1.5f, (float)ActualHeight / 2, 0);
    }

    private void Move()
    {
        var shouldMove = IsRunning && IsLoaded && Look.Current.Animations;
        if (shouldMove == isMoving) return;
        isMoving = shouldMove;
        for (var i = 0; i < bars.Length; i++)
        {
            var visual = ElementCompositionPreview.GetElementVisual(bars[i]);
            var (seconds, heights) = Loops[i];
            var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
            if (shouldMove)
            {
                for (var at = 0; at < heights.Length; at++) animation.InsertKeyFrame(at / (heights.Length - 1f), heights[at]);
                animation.Duration = TimeSpan.FromSeconds(seconds);
                animation.IterationBehavior = AnimationIterationBehavior.Forever;
            }
            else
            {
                animation.InsertKeyFrame(1, Resting);
                animation.Duration = TimeSpan.FromMilliseconds(200);
            }
            visual.StartAnimation("Scale.Y", animation);
        }
    }
}
