using System;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Rise.App.Player.Helpers;
using Windows.Foundation;

namespace Rise.App.Player;

// A card that was downloaded flies from those there are to download to its place among the downloaded ones, and the others
// make room for it.
public sealed partial class VisualiserPicker
{
    private static readonly TimeSpan FlightTime = TimeSpan.FromMilliseconds(520);
    private static readonly TimeSpan GlideTime = TimeSpan.FromMilliseconds(420);
    private const double CardGap = 10;
    private const double LiftedScale = 1.06;

    private VisualiserCard? flying;
    private DispatcherQueueTimer? glideEnds;

    private void MoveToDownloaded(VisualiserCard card)
    {
        var index = online.IndexOf(card);
        var from = index >= 0 ? Online.TryGetElement(index) as FrameworkElement : null;
        // Where it is in the window. The page may scroll by itself as the sections above get another height.
        var frame = (UIElement?)scroller ?? this;
        var start = from?.TransformToVisual(frame).TransformPoint(default);
        var (width, height, picture) = (from?.ActualWidth ?? 0, from?.ActualHeight ?? 0, card.Picture);

        var isFlying = start is not null && width > 0 && Motion.IsOn;
        LetCardsGlide();
        foreach (var same in online.Where(other => string.Equals(other.Id, card.Id, StringComparison.OrdinalIgnoreCase)).ToArray()) online.Remove(same);
        ShowCount();
        Sync();
        if (downloaded.FirstOrDefault(other => string.Equals(other.Id, card.Id, StringComparison.OrdinalIgnoreCase)) is not { } landed) return;
        landed.Take(picture);
        if (!isFlying) return;

        flying = landed;
        var place = downloaded.IndexOf(landed);
        if (Downloaded.TryGetElement(place) is { } early) early.Opacity = 0;
        UpdateLayout();
        // Out of sight, its place has no card yet, so this is worked out as the layout does it.
        var columns = Math.Max(1, (int)Math.Round((Downloaded.ActualWidth + CardGap) / (width + CardGap)));
        var end = Downloaded.TransformToVisual(this)
            .TransformPoint(new Point(place % columns * (width + CardGap), place / columns * (height + CardGap)));
        Fly(landed, frame.TransformToVisual(this).TransformPoint(start!.Value), end, width, height);
    }

    private void Fly(VisualiserCard card, Point from, Point to, double width, double height)
    {
        var way = new CompositeTransform { CenterX = width / 2, CenterY = height / 2, TranslateX = to.X, TranslateY = to.Y };
        var copy = new ContentPresenter
        {
            Content = card,
            ContentTemplate = (DataTemplate)Resources["CardTemplate"],
            Width = width,
            Height = height,
            RenderTransform = way,
        };
        Flights.Children.Add(copy);

        var board = new Storyboard();
        void Add(string property, Timeline animation)
        {
            Storyboard.SetTarget(animation, way);
            Storyboard.SetTargetProperty(animation, property);
            board.Children.Add(animation);
        }
        Timeline Move(double start, double end) => new DoubleAnimation
        {
            From = start,
            To = end,
            Duration = FlightTime,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        // It is picked up, carried over and put down.
        Timeline Lift() => new DoubleAnimationUsingKeyFrames
        {
            KeyFrames =
            {
                new EasingDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 1 },
                new EasingDoubleKeyFrame { KeyTime = FlightTime * 0.4, Value = LiftedScale, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } },
                new EasingDoubleKeyFrame { KeyTime = FlightTime, Value = 1, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } },
            },
        };
        Add(nameof(CompositeTransform.TranslateX), Move(from.X, to.X));
        Add(nameof(CompositeTransform.TranslateY), Move(from.Y, to.Y));
        Add(nameof(CompositeTransform.ScaleX), Lift());
        Add(nameof(CompositeTransform.ScaleY), Lift());
        board.Completed += (_, _) =>
        {
            if (flying == card) flying = null;
            var index = downloaded.IndexOf(card);
            if (index >= 0 && Downloaded.TryGetElement(index) is { } landed) landed.Opacity = 1;
            Flights.Children.Remove(copy);
        };
        board.Play();
    }

    // Whatever gets another place in the next moment glides there. Not for longer, or cards would also fly about as the
    // page is scrolled.
    private void LetCardsGlide()
    {
        if (!IsLoaded || !Motion.IsOn) return;
        var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        var glide = compositor.CreateVector3KeyFrameAnimation();
        glide.Target = "Offset";
        glide.InsertExpressionKeyFrame(1, "this.FinalValue", compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0), new Vector2(0, 1)));
        glide.Duration = GlideTime;
        var animations = compositor.CreateImplicitAnimationCollection();
        animations["Offset"] = glide;
        SetGlide(animations);
        if (glideEnds is null)
        {
            glideEnds = DispatcherQueue.CreateTimer();
            glideEnds.Interval = GlideTime + TimeSpan.FromMilliseconds(80);
            glideEnds.IsRepeating = false;
            glideEnds.OnTick(this, static picker => picker.SetGlide(null));
        }
        glideEnds.Stop();
        glideEnds.Start();
    }

    private void SetGlide(Microsoft.UI.Composition.ImplicitAnimationCollection? animations)
    {
        ElementCompositionPreview.GetElementVisual(OnlinePanel).ImplicitAnimations = animations;
        foreach (var list in new[] { Downloaded, Online })
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(list); i++)
                if (VisualTreeHelper.GetChild(list, i) is UIElement card) ElementCompositionPreview.GetElementVisual(card).ImplicitAnimations = animations;
    }
}
