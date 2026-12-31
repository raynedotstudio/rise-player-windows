using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Helpers;

namespace Rise.App.Player.Controls;

/// <summary>Covers a page while something is dragged over it, and says what dropping it does.</summary>
public sealed partial class DropPrompt : UserControl
{
    private Storyboard? storyboard;
    private bool isShown;

    /// <summary>Set by a page that takes what is over it now, for the pages around it, whose handlers run after its own. The
    /// window clears it. What the event itself says cannot tell: it still has the answer to the event before.</summary>
    internal static bool IsTaken { get; set; }

    public DropPrompt() => InitializeComponent();

    public string Glyph
    {
        get => Icon.Glyph;
        set => Icon.Glyph = value;
    }

    /// <summary>Shows what a drop does. The pointer goes through to what is below.</summary>
    internal void Show(string title, string message) => Show(title, message, isWorking: false);

    /// <summary>Shows what is being done with what was dropped, and keeps clicks away until then.</summary>
    internal void ShowProgress(string title, string message) => Show(title, message, isWorking: true);

    internal void Hide()
    {
        IsHitTestVisible = false;
        if (!isShown) return;
        isShown = false;
        var fade = Start(Animated(this, "Opacity", Opacity, 0, 150));
        fade.Completed += (_, _) =>
        {
            if (isShown) return;
            Progress.Visibility = Visibility.Collapsed;
            Visibility = Visibility.Collapsed;
        };
        fade.Play();
    }

    private void Show(string title, string message, bool isWorking)
    {
        View.Title = title;
        View.Message = message;
        Progress.Visibility = isWorking.ToVisibility();
        IsHitTestVisible = isWorking;
        if (isShown) return;
        isShown = true;
        Visibility = Visibility.Visible;
        Start(
            Animated(this, "Opacity", Opacity, 1, 180),
            Animated(ViewTransform, "ScaleX", 0.92, 1, 220),
            Animated(ViewTransform, "ScaleY", 0.92, 1, 220),
            Animated(ViewTransform, "TranslateY", 24, 0, 220)).Play();
    }

    // Not played yet.
    private Storyboard Start(params DoubleAnimation[] animations)
    {
        // Stopping it puts back the opacity from before it, which the next one has already read.
        storyboard?.Stop();
        storyboard = new Storyboard();
        foreach (var animation in animations) storyboard.Children.Add(animation);
        return storyboard;
    }

    private static DoubleAnimation Animated(DependencyObject target, string property, double from, double to, int milliseconds)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }
}
