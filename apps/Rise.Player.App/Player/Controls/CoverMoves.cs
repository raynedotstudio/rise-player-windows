using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;
using Windows.Foundation;

namespace Rise.App.Player.Controls;

/// <summary>
/// Takes covers from where one view of a page had them to where the next one has them. Places are those on the page.
/// </summary>
internal static class CoverMoves
{
    internal static readonly TimeSpan Time = TimeSpan.FromMilliseconds(340);
    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(220);
    // How far below its place a card starts that was not to be seen before.
    private const float Rise = 28;

    /// <summary>How far a move is after a share of its time: it sets off at once and comes to rest gently.</summary>
    internal static double Ease(double share) => 1 - Math.Pow(1 - Math.Clamp(share, 0, 1), 4);

    /// <summary>Where the covers of a list are that can be seen.</summary>
    internal static Dictionary<object, Rect> PlacesIn(ListViewBase cards, IReadOnlyList<object> items, UIElement on)
    {
        var places = new Dictionary<object, Rect>(ReferenceEqualityComparer.Instance);
        var (above, height) = (cards.TransformToVisual(on).TransformPoint(default).Y, cards.ActualHeight);
        foreach (var (item, container) in Shown(cards, items))
        {
            var place = PlaceOf(CoverOf(container), on);
            if (place.Bottom > above && place.Top < above + height && place.Width > 0) places[item] = place;
        }
        return places;
    }

    /// <summary>Has the cards of a list come to their places from where their covers were before.</summary>
    internal static void Arrive(ListViewBase cards, IReadOnlyList<object> items, IReadOnlyDictionary<object, Rect> from, UIElement on)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(cards).Compositor;
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1), new Vector2(0.3f, 1));
        foreach (var (item, container) in Shown(cards, items))
        {
            var visual = ElementCompositionPreview.GetElementVisual(container);
            ElementCompositionPreview.SetIsTranslationEnabled(container, true);
            var cover = CoverOf(container);
            if (!from.TryGetValue(item, out var before) || RestOf(cover, cards, on) is not { Height: > 0 } after)
            {
                Come(visual, "Translation", new Vector3(0, Rise, 0), Vector3.Zero);
                FadeIn(visual);
                continue;
            }
            visual.CenterPoint = new Vector3(OffsetIn(cover, container) + cover.ActualSize / 2, 0);
            var size = (float)(before.Height / after.Height);
            Come(visual, "Scale", new Vector3(size, size, 1), Vector3.One);
            Come(visual, "Translation", new Vector3(
                (float)(before.X + before.Width / 2 - after.X - after.Width / 2),
                (float)(before.Y + before.Height / 2 - after.Y - after.Height / 2), 0), Vector3.Zero);
            // The words would lie over other covers on the way.
            if (TextOf(container) is { } text) FadeIn(ElementCompositionPreview.GetElementVisual(text));
        }

        // Each is put at its start as well, as an animation may only begin some frames later.
        void Come(Visual visual, string what, Vector3 start, Vector3 end)
        {
            if (what == "Scale") visual.Scale = start;
            else visual.Properties.InsertVector3(what, start);
            var way = compositor.CreateVector3KeyFrameAnimation();
            way.InsertKeyFrame(0, start);
            way.InsertKeyFrame(1, end, easing);
            way.Duration = Time;
            visual.StartAnimation(what, way);
        }

        void FadeIn(Visual visual)
        {
            visual.Opacity = 0;
            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1, compositor.CreateCubicBezierEasingFunction(new Vector2(0.5f, 0), new Vector2(0.8f, 1)));
            fade.Duration = FadeTime;
            visual.StartAnimation("Opacity", fade);
        }
    }

    private static IEnumerable<(object Item, FrameworkElement Container)> Shown(ListViewBase cards, IReadOnlyList<object> items)
    {
        if (cards.ItemsPanelRoot is not ItemsWrapGrid { FirstVisibleIndex: >= 0 and var first, LastVisibleIndex: var last }) yield break;
        for (var i = first; i <= last && i < items.Count; i++)
            if (cards.ContainerFromItem(items[i]) is FrameworkElement { ActualHeight: > 0 } container) yield return (items[i], container);
    }

    // The cover comes first in every card.
    private static FrameworkElement CoverOf(FrameworkElement container) =>
        container is ContentControl { ContentTemplateRoot: Panel { Children: [FrameworkElement { ActualHeight: > 0 } cover, ..] } } ? cover : container;

    private static UIElement? TextOf(FrameworkElement container) =>
        container is ContentControl { ContentTemplateRoot: Panel { Children: [_, var text, ..] } } ? text : null;

    // Where it will be at rest. It may still be on its way from the last change, which its place on screen has in it.
    private static Rect RestOf(FrameworkElement element, ListViewBase cards, UIElement on)
    {
        if (VisualTreeHelpers.FindDescendant<ScrollViewer>(cards) is not { Content: UIElement content } scroller) return PlaceOf(element, on);
        var start = scroller.TransformToVisual(on).TransformPoint(default);
        var offset = OffsetIn(element, content);
        return new Rect(start.X + offset.X - scroller.HorizontalOffset, start.Y + offset.Y - scroller.VerticalOffset, element.ActualWidth, element.ActualHeight);
    }

    private static Vector2 OffsetIn(UIElement element, UIElement around)
    {
        var offset = Vector2.Zero;
        for (UIElement? at = element; at is not null && !ReferenceEquals(at, around); at = VisualTreeHelper.GetParent(at) as UIElement)
            offset += new Vector2(at.ActualOffset.X, at.ActualOffset.Y);
        // The space around the cards is that of what holds them.
        return around is ItemsPresenter ? offset + new Vector2(around.ActualOffset.X, around.ActualOffset.Y) : offset;
    }

    private static Rect PlaceOf(FrameworkElement element, UIElement on) =>
        element.TransformToVisual(on).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
}
