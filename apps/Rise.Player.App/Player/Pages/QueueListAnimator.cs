using System;
using System.Linq;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Slides the queue list in after a shuffle, and moves the bars on the song playing.
internal sealed class QueueListAnimator
{
    private static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(200);
    private const double SlideDistance = 16;

    private readonly ListView list;
    private readonly ScaleTransform[] bars;
    private readonly DispatcherQueueTimer waveformTimer;
    private double wavePhase;

    public QueueListAnimator(ListView list, Panel waveform, DispatcherQueue dispatcher)
    {
        this.list = list;
        bars = waveform.Children.OfType<Rectangle>().Select(bar => bar.RenderTransform).OfType<ScaleTransform>().ToArray();
        waveformTimer = dispatcher.CreateTimer();
        waveformTimer.Interval = TimeSpan.FromMilliseconds(120);
        waveformTimer.Tick += (_, _) => MoveBars();
    }

    // The rows change under the list while it is faded out, so a shuffle reads as one movement.
    public void SlideIn()
    {
        if (list.RenderTransform is not TranslateTransform translate) list.RenderTransform = translate = new TranslateTransform();
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = SlideTime, EasingFunction = ease };
        Storyboard.SetTarget(fade, list);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var slide = new DoubleAnimation { From = SlideDistance, To = 0, Duration = SlideTime, EasingFunction = ease };
        Storyboard.SetTarget(slide, translate);
        Storyboard.SetTargetProperty(slide, "Y");
        new Storyboard { Children = { fade, slide } }.Play();
    }

    public void SetWaveformRunning(bool isRunning)
    {
        if (isRunning == waveformTimer.IsRunning) return;
        if (isRunning) waveformTimer.Start();
        else waveformTimer.Stop();
    }

    private void MoveBars()
    {
        wavePhase += 0.9;
        for (var i = 0; i < bars.Length; i++) bars[i].ScaleY = 0.45 + (0.4 * Math.Abs(Math.Sin(wavePhase + (1.3 * i))));
    }
}
