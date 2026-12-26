using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player.Controls;

// One ProgressBar per chapter, separated by 1px StackPanel spacing, so the gaps read as chapter breaks.
// Positions are ratios (0..1) of the full duration, in ascending order.
public sealed partial class ChapterProgressBar : UserControl
{
    public static readonly DependencyProperty ChapterPositionsProperty = DependencyProperty.Register(
        nameof(ChapterPositions), typeof(double[]), typeof(ChapterProgressBar),
        new PropertyMetadata(Array.Empty<double>(), (d, _) => ((ChapterProgressBar)d).Rebuild()));

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(ChapterProgressBar),
        new PropertyMetadata(0d, (d, _) => ((ChapterProgressBar)d).UpdateProgress()));

    public ChapterProgressBar()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Rebuild();
        Loaded += (_, _) =>
        {
            Look.Current.PropertyChanged -= OnLookChanged;
            Look.Current.PropertyChanged += OnLookChanged;
            ApplyLook();
        };
        Unloaded += (_, _) => Look.Current.PropertyChanged -= OnLookChanged;
    }

    public double[] ChapterPositions
    {
        get => (double[])GetValue(ChapterPositionsProperty);
        set => SetValue(ChapterPositionsProperty, value);
    }

    // Overall progress 0..1 across the whole duration.
    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public static readonly DependencyProperty LoadedProperty = DependencyProperty.Register(
        nameof(LoadedFraction), typeof(double), typeof(ChapterProgressBar),
        new PropertyMetadata(0d, (d, _) => ((ChapterProgressBar)d).UpdateLoaded()));

    // How much of a stream has loaded, 0..1. 0 shows nothing.
    public double LoadedFraction
    {
        get => (double)GetValue(LoadedProperty);
        set => SetValue(LoadedProperty, value);
    }

    private void UpdateLoaded()
    {
        LoadedBar.Width = Math.Max(0, LoadedFraction * ActualWidth);
        LoadedBar.Height = Look.Current.SeekBarHeight;
        LoadedBar.CornerRadius = new CornerRadius(Look.Current.SeekBarHeight / 2.0);
    }

    private readonly List<ProgressBar> segments = [];
    private double[] segmentStarts = [0];
    private double[] segmentEnds = [1];

    private void Rebuild()
    {
        var bounds = ChapterPositions.Where(r => r > 0 && r < 1).Distinct().OrderBy(r => r).ToArray();
        segmentStarts = new[] { 0d }.Concat(bounds).ToArray();
        segmentEnds = bounds.Concat(new[] { 1d }).ToArray();

        // Star-sized columns scale with the control, so the segments need no width tracking.
        SegmentsGrid.ColumnDefinitions.Clear();
        SegmentsGrid.Children.Clear();
        segments.Clear();
        for (var i = 0; i < segmentStarts.Length; i++)
        {
            var span = Math.Max(segmentEnds[i] - segmentStarts[i], 0.0001);
            SegmentsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(span, GridUnitType.Star) });

            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Height = Look.Current.SeekBarHeight,
                // The control's own least height is more than the thin bar's.
                MinHeight = Look.Current.SeekBarHeight,
                VerticalAlignment = VerticalAlignment.Center,
                Value = 0,
            };
            Grid.SetColumn(bar, i);
            SegmentsGrid.Children.Add(bar);
            segments.Add(bar);
        }

        UpdateProgress();
        UpdateLoaded();
    }

    private void OnLookChanged(object? sender, PropertyChangedEventArgs e) => ApplyLook();

    private void ApplyLook()
    {
        if (segments.Count > 0 && segments[0].Height != Look.Current.SeekBarHeight) Rebuild();
    }

    // A step shorter than this is not seen to glide.
    private const double SmallStep = 4;
    private double shownProgress;

    // Fills each segment left to right as the overall progress passes it.
    private void UpdateProgress()
    {
        var isSmallStep = Math.Abs(Progress - shownProgress) * ActualWidth < SmallStep;
        shownProgress = Progress;
        for (var i = 0; i < segments.Count; i++)
        {
            var span = segmentEnds[i] - segmentStarts[i];
            var value = span <= 0 ? 0 : Math.Clamp((Progress - segmentStarts[i]) / span, 0, 1) * 100;
            if (segments[i].Value == value) continue;
            segments[i].Value = value;
            if (isSmallStep) EndGlide(segments[i]);
        }
    }

    // A progress bar glides to each new value. While a song plays that never stops, and the whole window is drawn at the
    // screen's full rate to move the bar by a pixel or two. Going through its states without transitions ends the glide.
    private static void EndGlide(ProgressBar bar)
    {
        VisualStateManager.GoToState(bar, "Updating", useTransitions: false);
        VisualStateManager.GoToState(bar, "Determinate", useTransitions: false);
    }
}
