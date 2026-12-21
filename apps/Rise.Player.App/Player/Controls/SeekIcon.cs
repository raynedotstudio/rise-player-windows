using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player;

/// <summary>
/// Vector rewind/fast-forward circular arrow icon displaying the configured seek duration.
/// Uses <see cref="PathIcon"/> and <see cref="TextBlock"/> inside a <see cref="Grid"/> so both
/// inherit <c>Foreground</c> natively from parent buttons and theme resources.
/// </summary>
public sealed class SeekIcon : Grid
{
    public static readonly DependencyProperty ForwardProperty = DependencyProperty.Register(
        nameof(Forward), typeof(bool), typeof(SeekIcon),
        new PropertyMetadata(false, (d, _) => ((SeekIcon)d).UpdateDirection()));

    public static readonly DependencyProperty SecondsProperty = DependencyProperty.Register(
        nameof(Seconds), typeof(int), typeof(SeekIcon),
        new PropertyMetadata(10, (d, _) => ((SeekIcon)d).UpdateSeconds()));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(SeekIcon),
        new PropertyMetadata(16.0, (d, _) => ((SeekIcon)d).UpdateSize()));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(SeekIcon),
        new PropertyMetadata(null, (d, e) => ((SeekIcon)d).ApplyExplicitForeground(e.NewValue as Brush)));

    private readonly Viewbox viewbox;
    private readonly PathIcon arrowIcon;
    private readonly ScaleTransform directionScale;
    private readonly TextBlock label;

    public SeekIcon()
    {
        directionScale = new ScaleTransform { CenterX = 8, CenterY = 8, ScaleX = -1, ScaleY = 1 };
        arrowIcon = new PathIcon
        {
            Width = 16,
            Height = 16,
            RenderTransform = directionScale,
            Data = CreateArrowFillGeometry()
        };

        label = new TextBlock
        {
            Text = "10",
            FontSize = 6.2,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 0, 0),
            IsTextScaleFactorEnabled = false
        };

        var canvas = new Grid { Width = 16, Height = 16 };
        canvas.Children.Add(arrowIcon);
        canvas.Children.Add(label);

        viewbox = new Viewbox
        {
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            Child = canvas
        };

        Children.Add(viewbox);
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;

        UpdateDirection();
        UpdateSeconds();
        UpdateSize();
    }

    public bool Forward
    {
        get => (bool)GetValue(ForwardProperty);
        set => SetValue(ForwardProperty, value);
    }

    public int Seconds
    {
        get => (int)GetValue(SecondsProperty);
        set => SetValue(SecondsProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }

    public Brush? Foreground
    {
        get => (Brush?)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    private void UpdateDirection() => directionScale.ScaleX = Forward ? 1 : -1;

    private void UpdateSeconds() => label.Text = Seconds.ToString();

    private void UpdateSize()
    {
        var size = Size > 0 ? Size : 16;
        viewbox.Width = size;
        viewbox.Height = size;
    }

    private void ApplyExplicitForeground(Brush? brush)
    {
        if (brush is null)
        {
            arrowIcon.ClearValue(IconElement.ForegroundProperty);
            label.ClearValue(TextBlock.ForegroundProperty);
        }
        else
        {
            arrowIcon.Foreground = brush;
            label.Foreground = brush;
        }
    }

    private static PathGeometry CreateArrowFillGeometry()
    {
        // Filled outline of a 1.25px circular arc (1:30 clockwise to 12:00) + right-pointing chevron; mirrored for rewind.
        var arcFigure = new PathFigure
        {
            StartPoint = new Windows.Foundation.Point(11.11, 5.14),
            IsClosed = true,
            IsFilled = true
        };
        arcFigure.Segments.Add(new ArcSegment
        {
            Point = new Windows.Foundation.Point(12.04, 4.30),
            Size = new Windows.Foundation.Size(0.625, 0.625),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = false
        });
        arcFigure.Segments.Add(new ArcSegment
        {
            Point = new Windows.Foundation.Point(8.0, 2.525),
            Size = new Windows.Foundation.Size(5.475, 5.475),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = true
        });
        arcFigure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(8.0, 3.775) });
        arcFigure.Segments.Add(new ArcSegment
        {
            Point = new Windows.Foundation.Point(11.11, 5.14),
            Size = new Windows.Foundation.Size(4.225, 4.225),
            SweepDirection = SweepDirection.Counterclockwise,
            IsLargeArc = true
        });

        var headFigure = new PathFigure
        {
            StartPoint = new Windows.Foundation.Point(6.6, 1.15),
            IsClosed = true,
            IsFilled = true
        };
        headFigure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(8.9, 3.2) });
        headFigure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(6.6, 5.25) });
        headFigure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(5.95, 4.55) });
        headFigure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(7.45, 3.2) });
        headFigure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(5.95, 1.85) });

        var geometry = new PathGeometry { FillRule = FillRule.Nonzero };
        geometry.Figures.Add(arcFigure);
        geometry.Figures.Add(headFigure);
        return geometry;
    }
}
