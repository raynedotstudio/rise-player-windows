using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Helpers;

namespace Rise.App.Player.Controls;

/// <summary>Makes a play button spring up under the pointer, and back when it leaves.</summary>
internal static class PlayButtonBounce
{
    private const double HoverScale = 1.12;

    internal static void Apply(Button button)
    {
        var scale = new ScaleTransform();
        button.RenderTransform = scale;
        button.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        void OnHoverChanged(object sender, PointerRoutedEventArgs args) => Bounce(scale, button.IsPointerOver ? HoverScale : 1);
        button.PointerEntered += OnHoverChanged;
        button.PointerExited += OnHoverChanged;
        button.PointerCanceled += OnHoverChanged;
    }

    private static void Bounce(ScaleTransform scale, double target)
    {
        var ease = new ElasticEase { EasingMode = EasingMode.EaseOut, Oscillations = 2, Springiness = 6 };
        var storyboard = new Storyboard();
        foreach (var property in new[] { "ScaleX", "ScaleY" })
        {
            var animation = new DoubleAnimation { To = target, Duration = new Duration(TimeSpan.FromMilliseconds(600)), EasingFunction = ease };
            Storyboard.SetTarget(animation, scale);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }
        storyboard.Play();
    }
}
