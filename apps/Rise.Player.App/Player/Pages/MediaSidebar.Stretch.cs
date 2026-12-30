using System;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Controls;
using Windows.Foundation;

namespace Rise.App.Player;

// The panel grows and shrinks. Over the page, it takes the room of the title bar and of the playback controls while those are
// hidden. As it is pinned, the card grows out to the edges of the window and turns into a part of it, and back again.
public sealed partial class MediaSidebar
{
    /// <summary>How long it takes for the title bar and the controls. What moves along with it takes as long.</summary>
    internal const int StretchMilliseconds = 300;
    private const double StretchPower = 3;
    private const double CardRadius = 8;
    // The card is as good as see-through from here on, so what is behind it has to be there.
    private const double BackdropWhole = 0.5;

    // How far the page in it is from the top and the bottom of the window, and how much of it is part of the window, from 0 for
    // the card to 1 for pinned.
    private readonly record struct Shape(double Top, double Bottom, double Pinned);

    private bool reachesTop;
    private bool reachesBottom;
    // Whether it has a column of its own. It stays so while it slides out.
    private bool isColumn;
    private bool isStretching;
    private long stretchStarted;
    private int stretchTakes;
    private double stretchPower;
    private Shape stretchFrom;

    /// <summary>Raised when it moves or changes its shape, or starts to.</summary>
    internal event Action? Moved;

    /// <summary>Its card in what the sidebar lies in at this moment, and how much of that is there. Null while it is closed.</summary>
    internal VisualiserPanel? PanelNow
    {
        get
        {
            if (Visibility != Visibility.Visible || ActualWidth == 0 || Parent is not FrameworkElement host) return null;
            var shape = ShapeNow;
            var top = shape.Top - (TitleBarHeight * shape.Pinned);
            var height = host.ActualHeight - top - shape.Bottom + (EdgeGap * shape.Pinned);
            var left = host.ActualWidth - EdgeGap - ActualWidth + motion.Current(Slide, nameof(TranslateTransform.X), Slide.X);
            return new(left, top, ActualWidth + (EdgeGap * shape.Pinned), Math.Max(0, height), CardRadius * (1 - shape.Pinned), 1 - shape.Pinned);
        }
    }

    /// <summary>Acrylic cannot see the visualiser. Over that, the card is see-through and the visualiser is blurred behind it.</summary>
    internal bool IsOverVisualiser
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            var there = 1 - ShapeNow.Pinned;
            HoverAnimation.FadeTo(CardAcrylic, value ? 0 : there, StretchMilliseconds);
            HoverAnimation.FadeTo(CardOverVisualiser, value ? there : 0, StretchMilliseconds);
        }
    }

    /// <summary>Says which ends of the page are free for it.</summary>
    internal void Stretch(bool toTop, bool toBottom)
    {
        if (reachesTop == toTop && reachesBottom == toBottom) return;
        // Pinned, it has all of the height already.
        if (!isColumn) Reshape(StretchMilliseconds, StretchPower);
        (reachesTop, reachesBottom) = (toTop, toBottom);
        Arrange();
    }

    // Has it go from the shape it has now to the one it is about to be given.
    private void Reshape(int milliseconds, double power)
    {
        if (shownPage is null || pageWidth <= 0 || !IsLoaded || !Helpers.Motion.IsOn)
        {
            StopStretching();
            return;
        }
        stretchFrom = ShapeNow;
        stretchStarted = Stopwatch.GetTimestamp();
        (stretchTakes, stretchPower) = (milliseconds, power);
        if (isStretching) return;
        isStretching = true;
        CompositionTarget.Rendering += OnStretching;
    }

    // What it has when it does not move.
    private Shape RestingShape
    {
        get
        {
            if (isColumn) return new(TitleBarHeight, EdgeGap, 1);
            var clearsBar = reachesBottom || barHeight == 0 || besideBar >= PanelWidth + (EdgeGap * 2);
            return new(reachesTop ? EdgeGap : TitleBarHeight, clearsBar ? EdgeGap : barHeight + EdgeGap, 0);
        }
    }

    private Shape ShapeNow
    {
        get
        {
            var to = RestingShape;
            if (!isStretching) return to;
            var left = Math.Pow(1 - Math.Clamp(Stopwatch.GetElapsedTime(stretchStarted).TotalMilliseconds / stretchTakes, 0, 1), stretchPower);
            double Between(double from, double rest) => rest + ((from - rest) * left);
            return new(Between(stretchFrom.Top, to.Top), Between(stretchFrom.Bottom, to.Bottom), Between(stretchFrom.Pinned, to.Pinned));
        }
    }

    private void OnStretching(object? sender, object e)
    {
        if (IsLoaded && Stopwatch.GetElapsedTime(stretchStarted).TotalMilliseconds < stretchTakes)
        {
            ShowShape(ShapeNow);
            return;
        }
        StopStretching();
        ArrangeInPlace();
    }

    // The page is laid out only once for a change of shape, as large as it gets. Only what is behind it gets another size: the page
    // moves, and is cut off where that ends.
    private void ShowShape(Shape shape)
    {
        var pinned = shape.Pinned;
        // Next to where the sidebar is laid out.
        var (top, bottom) = isStretching ? (shape.Top - EdgeGap, shape.Bottom - EdgeGap) : (0, 0);
        Card.Margin = PinnedBackdrop.Margin = WindowTint.Margin =
            new Thickness(0, top - (TitleBarHeight * pinned), -EdgeGap * pinned, bottom - (EdgeGap * pinned));
        var radius = CardRadius * (1 - pinned);
        Card.CornerRadius = PinnedBackdrop.CornerRadius = new CornerRadius(radius);
        WindowTint.RadiusX = WindowTint.RadiusY = radius;
        // The card fades out over the background of the window. That is whole under it, so nothing shines through on the way.
        // Its parts fade by themselves, as acrylic goes solid inside of something that is see-through.
        CardEdge.Opacity = 1 - pinned;
        CardAcrylic.Opacity = IsOverVisualiser ? 0 : 1 - pinned;
        CardOverVisualiser.Opacity = IsOverVisualiser ? 1 - pinned : 0;
        Card.Visibility = (pinned < 1).ToVisibility();
        PinnedBackdrop.Visibility = WindowTint.Visibility = (pinned > 0).ToVisibility();
        PinnedBackdrop.Opacity = Math.Clamp(pinned / BackdropWhole, 0, 1);
        // Its own opacity is how strong the tint is, and may be on its way somewhere.
        if (WindowTint.Fill is { } tinted) tinted.Opacity = PinnedBackdrop.Opacity;
        // Pinned, there is room up to the top of the window.
        ScrolledAway.Margin = new Thickness(0, -TitleBarHeight * pinned, 0, 0);

        InsideShift.Y = top;
        if (!isStretching)
        {
            Inside.Clip = null;
            return;
        }
        // Worked out rather than read, as it has only just been given another height.
        var height = ((Parent as FrameworkElement)?.ActualHeight ?? 0) - shape.Top - shape.Bottom;
        var above = TitleBarHeight * pinned;
        Inside.Clip = new RectangleGeometry { Rect = new Rect(0, -above, Inside.ActualWidth, Math.Max(0, height + above)) };
    }

    private void StopStretching()
    {
        if (!isStretching) return;
        isStretching = false;
        CompositionTarget.Rendering -= OnStretching;
        ShowShape(RestingShape);
    }
}
