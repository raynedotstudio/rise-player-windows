using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Rise.App.Player;

/// <summary>
/// Vector rewind/fast-forward circular arrow icon displaying the configured seek duration.
/// </summary>
public sealed class SeekIcon : UserControl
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

    private readonly Viewbox viewbox;
    private readonly Path arrowPath;
    private readonly ScaleTransform directionScale;
    private readonly TextBlock label;

    public SeekIcon()
    {
        directionScale = new ScaleTransform { CenterX = 8, CenterY = 8, ScaleX = -1, ScaleY = 1 };
        arrowPath = new Path
        {
            StrokeThickness = 1.25,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            RenderTransform = directionScale,
            Data = CreateArrowGeometry()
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
        canvas.Children.Add(arrowPath);
        canvas.Children.Add(label);

        viewbox = new Viewbox
        {
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            Child = canvas
        };

        Content = viewbox;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;

        RegisterPropertyChangedCallback(ForegroundProperty, (_, _) => SyncForeground());
        SyncForeground();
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

    private void UpdateDirection() => directionScale.ScaleX = Forward ? 1 : -1;

    private void UpdateSeconds() => label.Text = Seconds.ToString();

    private void UpdateSize()
    {
        var size = Size > 0 ? Size : 16;
        viewbox.Width = size;
        viewbox.Height = size;
    }

    private void SyncForeground()
    {
        var brush = Foreground ?? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
        arrowPath.Stroke = brush;
        label.Foreground = brush;
    }

    private static PathGeometry CreateArrowGeometry()
    {
        // Clockwise sweep from 1:30 around to 12:00 with a right-pointing chevron; mirrored for rewind.
        var arcFigure = new PathFigure
        {
            StartPoint = new Windows.Foundation.Point(11.6, 4.7),
            IsClosed = false
        };
        arcFigure.Segments.Add(new ArcSegment
        {
            Point = new Windows.Foundation.Point(8.0, 3.2),
            Size = new Windows.Foundation.Size(5.3, 5.3),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = true
        });

        var headFigure = new PathFigure
        {
            StartPoint = new Windows.Foundation.Point(6.4, 1.5),
            IsClosed = false
        };
        headFigure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(8.3, 3.2) });
        headFigure.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(6.4, 4.9) });

        var geometry = new PathGeometry();
        geometry.Figures.Add(arcFigure);
        geometry.Figures.Add(headFigure);
        return geometry;
    }
}
