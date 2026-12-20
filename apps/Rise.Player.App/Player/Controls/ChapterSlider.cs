using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace Rise.App.Player.Controls;

// Slider that snaps to chapter positions while dragging. Chapter gaps are drawn by a separate ChapterProgressBar-style row.
// ChapterPositions are ratios (0..1) of the slider range; positions outside that range are ignored.
internal sealed partial class ChapterSlider : Slider
{
    public static readonly DependencyProperty ChapterPositionsProperty = DependencyProperty.Register(
        nameof(ChapterPositions), typeof(double[]), typeof(ChapterSlider), new PropertyMetadata(Array.Empty<double>()));

    private const double SnapPixels = 6;

    private bool isDragging;

    public double[] ChapterPositions
    {
        get => (double[])GetValue(ChapterPositionsProperty);
        set => SetValue(ChapterPositionsProperty, value);
    }

    public ChapterSlider()
    {
        ValueChanged += OnChapterValueChanged;
    }

    protected override void OnPointerPressed(PointerRoutedEventArgs e)
    {
        isDragging = true;
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerRoutedEventArgs e)
    {
        isDragging = false;
        base.OnPointerReleased(e);
    }

    protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
    {
        isDragging = false;
        base.OnPointerCaptureLost(e);
    }

    // Snapping only applies while dragging, so keyboard and programmatic changes are untouched.
    private void OnChapterValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!isDragging) return;
        var snapped = SnapValue(e.NewValue);
        if (snapped.HasValue && snapped.Value != e.NewValue) Value = snapped.Value;
    }

    // Returns the chapter value within snap distance of the given value, if any.
    private double? SnapValue(double value)
    {
        var range = Maximum - Minimum;
        if (range <= 0 || ActualWidth <= 0) return null;
        var pixelsPerUnit = ActualWidth / range;
        foreach (var ratio in ChapterPositions.Where(r => r > 0 && r < 1))
        {
            var target = Minimum + ratio * range;
            if (Math.Abs(target - value) * pixelsPerUnit <= SnapPixels) return target;
        }
        return null;
    }
}
