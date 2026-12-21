using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using Windows.Foundation;

namespace Rise.App.Player.Controls;

/// <summary>
/// A lightweight horizontal panel with spacing. Unlike StackPanel it measures and arranges children
/// directly, and its desired width is the exact sum of its children so transport layout can decide
/// precisely which controls fit before anything is clipped.
/// </summary>
public sealed partial class TransportPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(TransportPanel), new PropertyMetadata(0d, OnSpacingChanged));

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    private static void OnSpacingChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((TransportPanel)sender).InvalidateMeasure();

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0;
        double height = 0;
        var count = 0;
        // Every child is measured, collapsed ones too, as the built-in panels do. A child skipped here has no measure to
        // fall back on when it is shown, and is then arranged at a stale zero width, under its neighbour, until hovered.
        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            if (child.Visibility == Visibility.Collapsed) continue;
            if (count++ > 0) width += Spacing;
            width += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        var count = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                child.Arrange(default);
                continue;
            }
            if (count++ > 0) x += Spacing;
            var width = child.DesiredSize.Width;
            var height = Math.Min(finalSize.Height, child.DesiredSize.Height);
            var y = Math.Max(0, (finalSize.Height - height) / 2);
            child.Arrange(new Rect(x, y, width, height));
            x += width;
        }
        return finalSize;
    }
}
