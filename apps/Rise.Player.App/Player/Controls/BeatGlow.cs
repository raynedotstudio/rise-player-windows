using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Services;
using Rise.App.Player.Helpers;

namespace Rise.App.Player.Controls;

/// <summary>
/// A faint light in the accent colour that seeps out from behind the album art and brightens a little with each beat. It
/// has the art's own shape: a shadow the art's size, blurred by the compositor, so only its strength changes as music
/// plays. It costs nothing while it cannot be seen.
/// </summary>
public sealed partial class BeatGlow : UserControl
{
    // How far the light reaches past each edge of the art, as a share of the art's size.
    private const double Reach = 0.07;
    private const double FadeInMs = 420;
    private const double FadeOutMs = 320;
    // The light's strength between beats, and at the height of one.
    private const double RestingStrength = 0.28;
    private const double BeatStrength = 0.62;
    // The light is set this often, and glides between settings by itself.
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(50);

    public static readonly DependencyProperty IsPlayingProperty = DependencyProperty.Register(
        nameof(IsPlaying), typeof(bool), typeof(BeatGlow), new PropertyMetadata(false, (d, _) => ((BeatGlow)d).UpdateDrawing()));

    public static readonly DependencyProperty ArtSizeProperty = DependencyProperty.Register(
        nameof(ArtSize), typeof(double), typeof(BeatGlow), new PropertyMetadata(0d, (d, e) => ((BeatGlow)d).Width = ((BeatGlow)d).Height = (double)e.NewValue));

    // Holds the accent colour, which the light follows. Never drawn.
    private readonly Border tint = new() { Style = (Style)Application.Current.Resources["BeatGlowStyle"] };
    private readonly SpriteVisual light;
    private readonly DropShadow shadow;
    // The art's outline, which gives the shadow its rounded corners. It is only ever seen through the shadow.
    private readonly CompositionRoundedRectangleGeometry outline;
    private readonly ShapeVisual outlineVisual;
    private readonly CompositionVisualSurface outlineSurface;
    private readonly DispatcherQueueTimer timer;
    private readonly AudioLevelMeter meter = new();
    private readonly MusicPulse pulse = new();
    private readonly OnScreenWatcher watcher;
    private SolidColorBrush? accent;
    private long accentWatch;
    private bool isDrawing;
    private long lastFrame;
    // How far the light has faded in, 0 to 1.
    private double presence;

    public BeatGlow()
    {
        IsHitTestVisible = false;
        IsTabStop = false;
        Content = tint;

        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        shadow = compositor.CreateDropShadow();
        outline = compositor.CreateRoundedRectangleGeometry();
        var filled = compositor.CreateSpriteShape(outline);
        filled.FillBrush = compositor.CreateColorBrush(Microsoft.UI.Colors.Black);
        outlineVisual = compositor.CreateShapeVisual();
        outlineVisual.Shapes.Add(filled);
        outlineSurface = compositor.CreateVisualSurface();
        outlineSurface.SourceVisual = outlineVisual;
        shadow.Mask = compositor.CreateSurfaceBrush(outlineSurface);
        light = compositor.CreateSpriteVisual();
        light.Shadow = shadow;
        light.Opacity = 0;
        var glide = compositor.CreateScalarKeyFrameAnimation();
        glide.InsertExpressionKeyFrame(1, "this.FinalValue", compositor.CreateLinearEasingFunction());
        glide.Duration = Step * 1.6;
        glide.Target = nameof(Visual.Opacity);
        light.ImplicitAnimations = compositor.CreateImplicitAnimationCollection();
        light.ImplicitAnimations[nameof(Visual.Opacity)] = glide;
        ElementCompositionPreview.SetElementChildVisual(tint, light);

        tint.SizeChanged += (_, _) => Reshape();
        timer = DispatcherQueue.CreateTimer();
        timer.Interval = Step;
        timer.Tick += (_, _) => OnStep();
        tint.RegisterPropertyChangedCallback(Border.BorderBrushProperty, (_, _) => WatchAccent());
        Loaded += (_, _) =>
        {
            WatchAccent();
            Look.Current.PropertyChanged -= OnLookChanged;
            Look.Current.PropertyChanged += OnLookChanged;
            ApplyLook();
        };
        // The brush belongs to the app and would keep a closed player's page alive.
        Unloaded += (_, _) =>
        {
            StopWatchingAccent();
            Look.Current.PropertyChanged -= OnLookChanged;
        };
        watcher = new OnScreenWatcher(this, UpdateDrawing);
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    /// <summary>The size of the art in front.</summary>
    public double ArtSize
    {
        get => (double)GetValue(ArtSizeProperty);
        set => SetValue(ArtSizeProperty, value);
    }

    private void OnLookChanged(object? sender, PropertyChangedEventArgs e) => ApplyLook();

    private void ApplyLook()
    {
        // The same rounding as the art in front.
        outline.CornerRadius = new Vector2((float)Look.Current.PlayingCorners);
        light.IsVisible = Look.Current.Glow != GlowKind.Off;
        UpdateDrawing();
    }

    private void Reshape()
    {
        var size = new Vector2((float)tint.ActualWidth, (float)tint.ActualHeight);
        light.Size = outline.Size = outlineVisual.Size = outlineSurface.SourceSize = size;
        shadow.BlurRadius = (float)(size.X * Reach * 2);
    }

    // Runs only while there is something to see changing.
    private void UpdateDrawing()
    {
        var canAnimate = Motion.IsOn && Look.Current.Glow == GlowKind.Beat;
        if (!canAnimate) presence = IsPlaying ? 1 : 0;
        var shouldDraw = canAnimate && watcher.IsOnScreen && (IsPlaying || presence > 0);
        meter.SetRunning(shouldDraw && IsPlaying);
        if (!shouldDraw && (!isDrawing || !canAnimate)) Show(beat: 0);
        if (shouldDraw == isDrawing) return;
        isDrawing = shouldDraw;
        if (shouldDraw)
        {
            lastFrame = Stopwatch.GetTimestamp();
            timer.Start();
        }
        else
        {
            timer.Stop();
        }
    }

    private void OnStep()
    {
        var now = Stopwatch.GetTimestamp();
        // A step after a stall moves things on as far as a slow one would, not all at once.
        var elapsedMs = Math.Min(100, Stopwatch.GetElapsedTime(lastFrame, now).TotalMilliseconds);
        lastFrame = now;
        presence = MusicPulse.Approach(presence, IsPlaying ? 1 : 0, elapsedMs, IsPlaying ? FadeInMs : FadeOutMs);
        if (!IsPlaying && presence < 0.01) presence = 0;
        Show(pulse.Next(meter.Peak, elapsedMs));
        if (presence == 0) UpdateDrawing();
    }

    private void Show(double beat) =>
        light.Opacity = (float)(presence * (RestingStrength + ((BeatStrength - RestingStrength) * beat)));

    // A shadow cannot take its colour from the theme, so the style puts the accent in an unused border brush and the
    // shadow follows it, through a change of theme and through each song's own accent.
    private void WatchAccent()
    {
        StopWatchingAccent();
        accent = tint.BorderBrush as SolidColorBrush;
        if (accent is not null) accentWatch = accent.RegisterPropertyChangedCallback(SolidColorBrush.ColorProperty, (_, _) => Colour());
        Colour();
    }

    private void StopWatchingAccent()
    {
        accent?.UnregisterPropertyChangedCallback(SolidColorBrush.ColorProperty, accentWatch);
        accent = null;
    }

    private void Colour()
    {
        if (accent is not null) shadow.Color = accent.Color;
    }
}
