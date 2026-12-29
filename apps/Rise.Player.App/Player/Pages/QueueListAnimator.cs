using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Helpers;

namespace Rise.App.Player;

// Slides the queue list in after a shuffle.
internal sealed class QueueListAnimator
{
    private static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(200);
    private const double SlideDistance = 16;

    private readonly ListView list;

    public QueueListAnimator(ListView list) => this.list = list;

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
}
