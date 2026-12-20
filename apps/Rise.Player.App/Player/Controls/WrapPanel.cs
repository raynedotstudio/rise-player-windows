using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using System;
using System.Collections.Generic;
using System.Numerics;
using Windows.Foundation;

namespace Rise.App.Player.Controls;

/// <summary>
/// A lightweight wrapping panel. Children flow left to right and wrap onto new rows when the
/// available width is exhausted, so toolbars and setting controls never clip on narrow windows.
/// </summary>
public sealed partial class WrapPanel : Panel
{
    private readonly HashSet<UIElement> arrangedChildren = new();
    private readonly Dictionary<UIElement, long> visibilityCallbacks = new();

    public WrapPanel()
    {
        Unloaded += OnUnloaded;
    }

    public static readonly DependencyProperty HorizontalSpacingProperty = DependencyProperty.Register(
        nameof(HorizontalSpacing), typeof(double), typeof(WrapPanel), new PropertyMetadata(0d, OnLayoutPropertyChanged));

    public static readonly DependencyProperty VerticalSpacingProperty = DependencyProperty.Register(
        nameof(VerticalSpacing), typeof(double), typeof(WrapPanel), new PropertyMetadata(0d, OnLayoutPropertyChanged));

    public double HorizontalSpacing
    {
        get => (double)GetValue(HorizontalSpacingProperty);
        set => SetValue(HorizontalSpacingProperty, value);
    }

    public double VerticalSpacing
    {
        get => (double)GetValue(VerticalSpacingProperty);
        set => SetValue(VerticalSpacingProperty, value);
    }

    private static void OnLayoutPropertyChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((WrapPanel)sender).InvalidateMeasure();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        arrangedChildren.Clear();
        foreach (var (child, token) in visibilityCallbacks)
        {
            child.UnregisterPropertyChangedCallback(VisibilityProperty, token);
            ElementCompositionPreview.GetElementVisual(child).ImplicitAnimations = null;
        }
        visibilityCallbacks.Clear();
    }

    private void TrackChild(UIElement child)
    {
        if (visibilityCallbacks.ContainsKey(child)) return;
        visibilityCallbacks[child] = child.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            InvalidateMeasure();
            InvalidateArrange();
        });
    }

    private static void EnsureOffsetAnimation(UIElement child)
    {
        var visual = ElementCompositionPreview.GetElementVisual(child);
        if (visual.ImplicitAnimations is not null) return;

        var compositor = visual.Compositor;
        var animation = compositor.CreateVector3KeyFrameAnimation();
        animation.Target = "Offset";
        animation.InsertExpressionKeyFrame(1.0f, "this.FinalValue",
            compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1.0f)));
        animation.Duration = TimeSpan.FromMilliseconds(220);

        var implicitAnimations = compositor.CreateImplicitAnimationCollection();
        implicitAnimations["Offset"] = animation;
        visual.ImplicitAnimations = implicitAnimations;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var maxWidth = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(0, availableSize.Width);
        double lineWidth = 0;
        double lineHeight = 0;
        double widestLine = 0;
        double totalHeight = 0;
        var hasChild = false;

        foreach (var child in Children)
        {
            TrackChild(child);
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            var size = child.DesiredSize;
            var gap = hasChild ? HorizontalSpacing : 0;
            if (lineWidth > 0 && lineWidth + gap + size.Width > maxWidth + 0.01)
            {
                widestLine = Math.Max(widestLine, lineWidth);
                totalHeight += lineHeight + VerticalSpacing;
                lineWidth = 0;
                lineHeight = 0;
                gap = 0;
            }
            if (lineWidth > 0) lineWidth += gap;
            lineWidth += size.Width;
            lineHeight = Math.Max(lineHeight, size.Height);
            hasChild = true;
        }

        widestLine = Math.Max(widestLine, lineWidth);
        totalHeight += lineHeight;
        return new Size(widestLine, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var maxWidth = Math.Max(0, finalSize.Width);
        double x = 0;
        double y = 0;
        double lineHeight = 0;
        var hasChild = false;

        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                arrangedChildren.Remove(child);
                continue;
            }

            if (arrangedChildren.Contains(child))
                EnsureOffsetAnimation(child);

            var size = child.DesiredSize;
            var gap = hasChild ? HorizontalSpacing : 0;
            if (x > 0 && x + gap + size.Width > maxWidth + 0.01)
            {
                y += lineHeight + VerticalSpacing;
                x = 0;
                lineHeight = 0;
                gap = 0;
            }
            if (x > 0) x += gap;
            child.Arrange(new Rect(x, y, size.Width, size.Height));
            arrangedChildren.Add(child);
            x += size.Width;
            lineHeight = Math.Max(lineHeight, size.Height);
            hasChild = true;
        }
        return finalSize;
    }
}
