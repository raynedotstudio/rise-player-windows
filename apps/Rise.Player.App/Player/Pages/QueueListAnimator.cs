using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Linq;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Animates the queue list and drives the playing-track waveform and row hover visuals.
internal sealed class QueueListAnimator
{
    private static readonly TimeSpan ShuffleOutDuration = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan ShuffleInDuration = TimeSpan.FromMilliseconds(160);

    private readonly ListView list;
    private readonly Func<string> playPauseGlyph;
    private readonly DispatcherTimer waveformTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherQueueTimer shuffleTimer;
    private double wavePhase;
    private bool pendingShuffleIn;

    public QueueListAnimator(ListView list, DispatcherQueue dispatcher, Func<string> playPauseGlyph)
    {
        this.list = list;
        this.playPauseGlyph = playPauseGlyph;
        waveformTimer.Tick += OnWaveformTick;
        shuffleTimer = dispatcher.CreateTimer();
        shuffleTimer.Interval = ShuffleOutDuration;
        shuffleTimer.IsRepeating = false;
    }

    // Fades the list out, then refreshes it and slides it back in once the new items are bound.
    public void Shuffle(Action refresh)
    {
        pendingShuffleIn = true;
        Run(0, 1, 0, 12, ShuffleOutDuration);
        shuffleTimer.Tick -= OnShuffleRefresh;
        shuffleTimer.Tick += OnShuffleRefresh;
        shuffleRefresh = refresh;
        shuffleTimer.Start();
    }

    private Action? shuffleRefresh;

    private void OnShuffleRefresh(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        shuffleRefresh?.Invoke();
    }

    // Called after the list is re-bound; plays the slide-in only when a shuffle is in flight.
    public void OnRefreshed()
    {
        if (!pendingShuffleIn) return;
        pendingShuffleIn = false;
        Run(0, 1, -12, 0, ShuffleInDuration);
    }

    public void CancelShuffle() => pendingShuffleIn = false;

    public void StartWaveform()
    {
        if (waveformTimer.IsEnabled) return;
        waveformTimer.Start();
    }

    public void StopWaveform() => waveformTimer.Stop();

    private void Run(double fromOpacity, double toOpacity, double fromY, double toY, TimeSpan duration)
    {
        var translate = list.RenderTransform as TranslateTransform;
        if (translate is null)
        {
            translate = new TranslateTransform();
            list.RenderTransform = translate;
        }
        var storyboard = new Storyboard();
        var opacity = new DoubleAnimation { From = fromOpacity, To = toOpacity, Duration = duration, EnableDependentAnimation = true };
        Storyboard.SetTarget(opacity, list);
        Storyboard.SetTargetProperty(opacity, "Opacity");
        var slide = new DoubleAnimation { From = fromY, To = toY, Duration = duration, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        Storyboard.SetTarget(slide, translate);
        Storyboard.SetTargetProperty(slide, "Y");
        storyboard.Children.Add(opacity);
        storyboard.Children.Add(slide);
        storyboard.Begin();
    }

    // Hover swaps the now-playing bars for a play/pause button and reveals the row actions.
    public void SetRowHovered(FrameworkElement row, bool hovered)
    {
        var isCurrent = row.DataContext is QueueItem { IsCurrent: true };
        if (FindDescendant<Grid>(row, g => g.Name == "WaveformBars") is { } bars)
            bars.Visibility = (!hovered).ToVisibility();
        if (FindDescendant<Grid>(row, g => g.Name == "QueuePlayPauseOverlay") is { } overlay)
        {
            overlay.Visibility = hovered.ToVisibility();
            if (FindDescendant<Button>(overlay, b => b.Name == "QueuePlayPauseButton") is { } button)
            {
                button.Tag = row.DataContext;
                // The glyph is the button's content, so it can be set before the button has ever been shown.
                if (button.Content is FontIcon icon)
                    icon.Glyph = isCurrent ? playPauseGlyph() : "\uE768";
            }
        }
        if (FindDescendant<StackPanel>(row, p => p.Name == "QueueRowActions") is { } actions) actions.Opacity = hovered ? 1 : 0;
    }

    private void OnWaveformTick(object? sender, object args)
    {
        wavePhase += 0.9;
        foreach (var item in list.Items)
        {
            if (item is not QueueItem { IsCurrent: true }) continue;
            if (list.ContainerFromItem(item) is not ListViewItem container) continue;
            if (FindDescendant<Grid>(container, g => g.Name == "WaveformBars") is not { } bars) continue;
            var index = 0;
            foreach (var bar in bars.Children.OfType<Rectangle>())
                if (bar.RenderTransform is ScaleTransform scale)
                    scale.ScaleY = 0.45 + 0.4 * Math.Abs(Math.Sin(wavePhase + 1.3 * index++));
        }
    }

    private static T? FindDescendant<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject =>
        VisualTreeHelpers.FindDescendant(root, predicate);
}
