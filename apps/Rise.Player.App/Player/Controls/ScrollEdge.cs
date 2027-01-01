using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;
using Rise.App.Player.Hub;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Rise.App.Player.Controls;

/// <summary>Where the content of a scroller goes on above it.</summary>
internal enum ScrollEdgePlace
{
    /// <summary>A page of the hub: behind its title and buttons, up to the top of the window.</summary>
    Window,

    /// <summary>A panel or dialog: behind what is above the list.</summary>
    Panel,

    /// <summary>A panel with nothing above its content.</summary>
    Open,
}

/// <summary>
/// Lets content scroll on past the top of its scroller, more and more blurred and faint the further up it goes. Most
/// pages and panels end below their title and buttons. What has scrolled past that end is drawn again here, behind
/// those, so the pages and their lists stay as they are. It begins a little below that end, so that there is no line
/// where the content turns blurred.
/// </summary>
internal sealed class ScrollEdge
{
    // The title bar with a little below it, on a page that fills the window.
    private const float BarHeight = 64;
    // Taken along below the edge, so that the blur has something to mix with there.
    private const float Below = 64;
    private const double LeastPageHeight = 160;
    private const string HolderName = "ScrollEdgeHolder";
    // A panel has other scrollers in it too, such as that of its tabs.
    private static readonly string[] KnownLists = ["ZoomedInList", "ItemList", "QueueList", "ControlList", "ActionList"];
    private static readonly string[] KnownScrollers = ["SettingsScroll", "StepScroll", "MenuItemsScrollViewer", "ResultsHost"];
    // The most that a page moves down from its place.
    private const float MostMoved = 96;
    /// <summary>How far below the end of a page it begins, once the page is scrolled by that much.</summary>
    internal const float Soft = 48;
    private const float PanelSoft = 32;
    // The lyrics put the line that is sung right at the top. Its words begin a little below this, and stay sharp.
    private const float OpenSoft = 12;
    // How far down a page is once all of it shows.
    private const int ShownFrom = 4;
    // As far as it goes in a panel, whose tabs are see-through and right above the list.
    private const float PanelFade = 36;
    // Longer than a page takes to slide in, which moves it away from its place.
    private static readonly TimeSpan PageSlide = TimeSpan.FromMilliseconds(700);

    // A page slides in from the side, and this does not. It waits until the page is all but there, and fades in above it.
    // Only then does it come down over the page, which is no longer drawn there: too early, there would be a line.
    private static readonly TimeSpan ShowAfter = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan LowerAfter = TimeSpan.FromMilliseconds(290);
    private static readonly TimeSpan ArriveTime = TimeSpan.FromMilliseconds(150);

    // From sharp to the most blurred. Each is mixed into the next on the way up. The first steps are small, as something
    // sharp mixed with something much more blurred looks like it glows.
    private static readonly float[] Blurs = [0, 1, 2.2f, 4.5f, 9, 16, 26];
    // Enough places along the fade for it to be a curve. A bend in it can be seen as a line across the window.
    private const int FadePlaces = 48;

    // How long it is from where it begins, if there is room for that, how much of this it takes to fade, and how much still
    // shows from there on. Buttons sit just above the end of most pages, and have to stay readable.
    private readonly record struct Shape(float Length, float FadedBy, float Left);
    private static readonly Shape AboveButtons = new(150, 0.55f, 0.14f);
    private static readonly Shape UnderBar = new(112, 1, 0.3f);
    // Nothing is left at the end of a panel, where it would be cut off.
    private static readonly Shape InPanel = new(PanelFade + PanelSoft, 1, 0);
    private static readonly Shape InOpen = new(100, 1, 0);
    // Above 1, it blurs slowly at first.
    private const float BlurCurve = 1.25f;

    private static readonly UISettings System = new();

    private readonly FrameworkElement behindPages;
    private readonly ScrollEdgePlace place;
    private FrameworkElement? page;
    private FrameworkElement? host;
    // A ScrollViewer or a ScrollView.
    private Control? scroller;
    private FrameworkElement? content;
    private SemanticZoom? zoom;
    private ContainerVisual? picture;
    // What the page is not drawn in where the picture is.
    private UIElement? cutOff;
    private float above;
    private CompositionVisualSurface? surface;
    private readonly System.Collections.Generic.List<CompositionSurfaceBrush> drawn = [];
    private readonly CompositionPropertySet? moving;
    // Has as Shown how much of this is seen yet, and as Lowered how much of its way down over the page it has come.
    private CompositionPropertySet? arriving;
    private bool isShown;
    private readonly DispatcherQueueTimer settled;
    private readonly DispatcherQueueTimer resting;

    /// <param name="behindPages">What this is drawn on. It lies behind the content, and ends where the content should.</param>
    /// <param name="moving">Has as Y how far below its place a page is drawn while it moves, which this then goes along with.</param>
    internal ScrollEdge(FrameworkElement behindPages, ScrollEdgePlace place = ScrollEdgePlace.Window, CompositionPropertySet? moving = null)
    {
        this.moving = moving;
        this.behindPages = behindPages;
        this.place = place;
        behindPages.SizeChanged += (_, _) => PlaceNowAndSettled();
        settled = behindPages.DispatcherQueue.CreateTimer();
        settled.Interval = PageSlide;
        settled.IsRepeating = false;
        settled.OnTick(this, static edge => edge.Place(isSettled: true));
        resting = behindPages.DispatcherQueue.CreateTimer();
        resting.Interval = PageSlide;
        resting.IsRepeating = false;
        resting.OnTick(this, static edge => edge.HideWhenEmpty());
    }

    /// <summary>Follows the page that is now on screen, or none.</summary>
    internal void Follow(object? shown)
    {
        if (ReferenceEquals(page, shown)) return;
        Leave();
        page = shown as FrameworkElement;
        if (page is null || !System.AdvancedEffectsEnabled) return;
        page.Loaded += OnPageLoaded;
        page.SizeChanged += OnPageSizeChanged;
        if (page is IHubScrolls scrolls) scrolls.ScrollerChanged += OnScrollerChanged;
        if (page.IsLoaded) FindScroller();
    }

    // A page is loaded again each time it is gone back to, and may still be scrolled down.
    private void OnPageLoaded(object sender, RoutedEventArgs e) => FindScroller();

    private void OnScrollerChanged(object? sender, EventArgs e) => FindScroller();

    // A panel that was opened a moment ago may not have had its list yet.
    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (scroller is null) FindScroller();
        else PlaceNowAndSettled();
    }

    // The lists have their scrollers only once they have been laid out.
    private void FindScroller() => page?.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (page is not { IsLoaded: true }) return;
        // A page with tabs can have another scroller for each. Cover Flow has none, and its page keeps that of the list.
        var found = ScrollerOf(page);
        if (scroller is not null && !ReferenceEquals(found, scroller) && (found is not null || !scroller.IsLoaded)) LeaveScroller();
        if (scroller is null)
        {
            scroller = found;
            if (scroller is null) return;
            if (scroller is ScrollViewer viewer) viewer.ViewChanged += OnViewChanged;
            else if (scroller is ScrollView view)
            {
                Wrap(view);
                view.ViewChanged += OnViewChanged;
            }
            scroller.SizeChanged += OnScrollerSizeChanged;
            zoom = VisualTreeHelpers.FindAncestor<SemanticZoom>(scroller);
            if (zoom is not null) zoom.ViewChangeStarted += OnZoomChanged;
            if (zoom is not null) zoom.ViewChangeCompleted += OnZoomChanged;
        }
        Update();
    });

    // A ScrollView moves its content in a way that Windows does not let be combined with drawing it elsewhere. What is
    // inside the content can be.
    internal static void Wrap(ScrollView view)
    {
        if (view.Content is null or Grid { Name: HolderName }) return;
        var (inner, at) = (view.Content, view.VerticalOffset);
        var holder = new Grid { Name = HolderName };
        view.Content = null;
        holder.Children.Add(inner);
        view.Content = holder;
        view.UpdateLayout();
        view.ScrollTo(0, at, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore));
    }

    // What scrolls below Cover Flow is not the page itself, and ends under the covers rather than under the title.
    internal static Control? ScrollerOf(DependencyObject page) =>
        AnyScrollerOf(page) is { } found && VisualTreeHelpers.FindAncestor<CoverFlowView>(found) is null ? found : null;

    private static Control? AnyScrollerOf(DependencyObject page)
    {
        // A dialog gives its scroller itself, and what follows only looks inside.
        if (page is ScrollViewer or ScrollView) return (Control)page;
        if (VisualTreeHelpers.FindAroundLists<ScrollView>(page, static _ => true) is { } view) return view;
        if (VisualTreeHelpers.FindAroundLists<ScrollViewer>(page, static s => Array.IndexOf(KnownScrollers, s.Name) >= 0) is { } known) return known;
        var list = page as ListViewBase ?? VisualTreeHelpers.FindAroundLists<ListViewBase>(page, static l => Array.IndexOf(KnownLists, l.Name) >= 0);
        if (list is not null) return VisualTreeHelpers.FindDescendant<ScrollViewer>(list);
        return VisualTreeHelpers.FindDescendant<ScrollViewer>(page, static s =>
            s.VerticalScrollMode != ScrollMode.Disabled && s.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
            s.ActualHeight >= LeastPageHeight);
    }

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => Update();

    private void OnViewChanged(ScrollView sender, object e) => Update();

    private double Scrolled => scroller switch
    {
        ScrollViewer viewer => viewer.VerticalOffset,
        ScrollView view => view.VerticalOffset,
        _ => 0,
    };

    private void OnScrollerSizeChanged(object sender, SizeChangedEventArgs e) => PlaceNowAndSettled();

    private void OnZoomChanged(object sender, SemanticZoomViewChangedEventArgs e) => Update();

    private void Update()
    {
        var show = (IsReady || Scrolled > 0) && zoom is not { IsZoomedInViewActive: false };
        if (picture is not null && show && content is Panel)
        {
            picture.IsVisible = true;
            resting.Start();
        }
        if (show == isShown) return;
        isShown = show;
        if (show && picture is null)
        {
            // Without it the content just ends at the top of its scroller.
            try { Make(); }
            catch (Exception error) when (error is UnauthorizedAccessException or COMException)
            {
                picture = null;
                return;
            }
        }
        if (picture is null)
        {
            // The list may not have had its content yet.
            isShown = false;
            return;
        }
        Place();
        if (show) settled.Start();
        if (show && content is Panel) resting.Start();
        picture.IsVisible = show;
    }

    // Lyrics fade away once they are sung, and a word that lights up has all of this drawn again, many times a second.
    // With nothing left to see here, that is for nothing.
    private void HideWhenEmpty()
    {
        if (!isShown || IsReady || picture is null || content is not Panel panel) return;
        var (top, bottom) = (Scrolled - above, Scrolled + SoftHere);
        foreach (var child in panel.Children)
        {
            var at = child.ActualOffset.Y;
            if (IsSeen(child) && at < bottom && at + child.ActualSize.Y > top) return;
        }
        picture.IsVisible = false;
    }

    // A line that is off screen leaves an empty place behind.
    private static bool IsSeen(UIElement element) => element.Opacity > 0 && element is not Border { Child: null or { Opacity: 0 } };

    private bool FillsWindow => page is HubArtistDetailsPage or CollectionDetailsPage or HubConcertPage;

    // On most pages it is there before they are scrolled, as making it takes a few frames, in which there would be nothing
    // above the edge. On one that fills the window it would cut off what is at the top.
    private bool IsReady => place == ScrollEdgePlace.Window && (!FillsWindow || Sticky is not null);

    // On its page the edge goes down as the header comes to stay at the top.
    private StickyHeader? Sticky => (page as IHasStickyHeader)?.Sticky;

    // Under a header the edge itself goes that much further down.
    private float SoftHere => Sticky is not null ? 0 : place switch
    {
        ScrollEdgePlace.Panel => PanelSoft,
        ScrollEdgePlace.Open => OpenSoft,
        _ => Soft,
    };

    private Shape ShapeHere => place switch
    {
        ScrollEdgePlace.Panel => InPanel,
        ScrollEdgePlace.Open => InOpen,
        _ => FillsWindow && Sticky is null ? UnderBar : AboveButtons,
    };

    private float Inset => Sticky is not null ? (float)StickyHeader.EdgeAfter : FillsWindow ? BarHeight : 0;

    // What the keyboard goes to is scrolled to the top of the scroller, where it would be blurred.
    private void OnBringIntoView(UIElement sender, BringIntoViewRequestedEventArgs e)
    {
        if (!double.IsNaN(e.VerticalAlignmentRatio) || scroller?.XamlRoot is not { } root) return;
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is not UIElement { FocusState: FocusState.Keyboard }) return;
        var (to, more) = (e.TargetRect, Inset + SoftHere);
        e.TargetRect = new Rect(to.X, to.Y - more, to.Width, to.Height + more);
    }

    private void Make()
    {
        if (scroller is null || page is null) return;
        content = scroller is ScrollView view ? (view.Content as Grid)?.Children[0] as FrameworkElement
            : VisualTreeHelpers.FindDescendant<ScrollContentPresenter>(scroller) is { } presenter &&
                VisualTreeHelper.GetChildrenCount(presenter) > 0
            ? VisualTreeHelper.GetChild(presenter, 0) as FrameworkElement
            : null;
        // A page that fills the window has its own background, which would cover anything behind it.
        host = FillsWindow ? page.FindName("Root") as FrameworkElement : behindPages;
        if (content is null || host is null) return;

        content.BringIntoViewRequested += OnBringIntoView;
        var visual = ElementCompositionPreview.GetElementVisual(content);
        var compositor = visual.Compositor;
        surface = compositor.CreateVisualSurface();
        surface.SourceVisual = visual;

        picture = compositor.CreateContainerVisual();
        var shape = ShapeHere;
        for (var i = 0; i < Blurs.Length; i++)
        {
            var brush = compositor.CreateSurfaceBrush(surface);
            brush.Stretch = CompositionStretch.None;
            brush.HorizontalAlignmentRatio = 0;
            brush.VerticalAlignmentRatio = 0;
            drawn.Add(brush);
            var masked = compositor.CreateMaskBrush();
            masked.Source = Blurs[i] > 0 ? Blurred(compositor, brush, Blurs[i]) : brush;
            masked.Mask = Fade(compositor, shape, i);
            var sprite = compositor.CreateSpriteVisual();
            sprite.RelativeSizeAdjustment = Vector2.One;
            sprite.Brush = masked;
            picture.Children.InsertAtTop(sprite);
        }
        ElementCompositionPreview.SetElementChildVisual(host, picture);
        Arrive(compositor);
    }

    private void Arrive(Compositor compositor)
    {
        arriving = compositor.CreatePropertySet();
        // On a page that fills the window this is part of the page, and comes along with it.
        var isAtOnce = FillsWindow || !Motion.IsOn;
        arriving.InsertScalar("Shown", isAtOnce ? 1 : 0);
        arriving.InsertScalar("Lowered", isAtOnce ? 1 : 0);
        if (isAtOnce) return;
        Start("Shown", ShowAfter);
        Start("Lowered", LowerAfter);

        void Start(string part, TimeSpan after)
        {
            var arrive = compositor.CreateScalarKeyFrameAnimation();
            arrive.InsertKeyFrame(0, 0);
            arrive.InsertKeyFrame(1, 1, compositor.CreateCubicBezierEasingFunction(new Vector2(0.3f, 0), new Vector2(0.3f, 1)));
            arrive.DelayTime = after;
            arrive.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            arrive.Duration = ArriveTime;
            arriving.StartAnimation(part, arrive);
        }
    }

    private static CompositionEffectBrush Blurred(Compositor compositor, CompositionSurfaceBrush brush, float blur)
    {
        var effect = compositor.CreateEffectFactory(new BlurEffect(new CompositionEffectSourceParameter("content"), blur)).CreateBrush();
        effect.SetSourceParameter("content", brush);
        return effect;
    }

    // The gradient runs down to where it begins. Above it, all is as at its start.
    private static CompositionLinearGradientBrush Fade(Compositor compositor, Shape shape, int layer)
    {
        var fade = compositor.CreateLinearGradientBrush();
        fade.MappingMode = CompositionMappingMode.Absolute;
        fade.StartPoint = Vector2.Zero;
        for (var i = 0; i <= FadePlaces; i++)
        {
            var place = (float)i / FadePlaces;
            var opacity = Opacity(shape, layer, 1 - place);
            fade.ColorStops.Add(compositor.CreateColorGradientStop(place, ColorHelper.FromArgb((byte)MathF.Round(255 * opacity), 255, 255, 255)));
        }
        return fade;
    }

    // A layer hides part of those below it, so each is given what makes up for that. Otherwise less shows where two of
    // them meet than on either side, as a pale line.
    private static float Opacity(Shape shape, int layer, float place)
    {
        var above = 0f;
        for (var i = layer + 1; i < Blurs.Length; i++) above += Share(shape, i, place);
        return above >= 1 ? 0 : Math.Clamp(Share(shape, layer, place) / (1 - above), 0, 1);
    }

    // How much of what is seen at a place, from where it begins at 0 to the end of its length at 1, comes from a layer.
    private static float Share(Shape shape, int layer, float place)
    {
        var shown = 1 - (1 - shape.Left) * Ease(place / shape.FadedBy);
        var blur = MathF.Pow(Math.Clamp(place, 0, 1), BlurCurve) * (Blurs.Length - 1);
        return shown * Ease(1 - MathF.Abs(blur - layer));
    }

    // Starts and ends level.
    private static float Ease(float value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }

    // Whatever changed the size, such as the menu opening, may still be moving things into place.
    private void PlaceNowAndSettled()
    {
        if (!isShown) return;
        Place();
        settled.Start();
    }

    // Where the scroller is on the host once the page has come to rest. A page slides in, and measured on its way it
    // would be off by as much as it still has to go.
    private Point AtRest(FrameworkElement scroller, FrameworkElement host, bool isSettled)
    {
        if (page is null || FillsWindow) return scroller.TransformToVisual(host).TransformPoint(default);
        // What is in the page is moved too, when its buttons go up beside the title. Just after such a change Windows can
        // still give the old place of something for a transform, while the offsets of the layout are right at once.
        UIElement from = !isSettled ? scroller : page is UserControl { Content: { } inner } ? inner : page;
        var at = scroller.TransformToVisual(from).TransformPoint(default);
        for (UIElement? element = from; element is not null; element = VisualTreeHelper.GetParent(element) as UIElement)
        {
            var parent = VisualTreeHelper.GetParent(element) as UIElement;
            at = new Point(at.X + element.ActualOffset.X, at.Y + element.ActualOffset.Y);
            if (parent is null || !IsAround(parent, host)) continue;
            var hostAt = host.TransformToVisual(parent).TransformPoint(default);
            return new Point(at.X - hostAt.X, at.Y - hostAt.Y);
        }
        return scroller.TransformToVisual(host).TransformPoint(default);
    }

    // A page in the middle of its place can be half a pixel off, and Windows then draws it on the nearest whole one. The
    // picture of it is drawn just where it is told, and would not meet it.
    private static Point OnPixels(Point at, FrameworkElement host)
    {
        var scale = host.XamlRoot?.RasterizationScale ?? 1;
        var start = host.TransformToVisual(null).TransformPoint(default);
        return new Point(Whole(start.X + at.X) - Whole(start.X), Whole(start.Y + at.Y) - Whole(start.Y));

        double Whole(double place) => Math.Floor(place * scale + 0.5) / scale;
    }

    private static bool IsAround(DependencyObject outer, DependencyObject? inner)
    {
        for (; inner is not null; inner = VisualTreeHelper.GetParent(inner))
            if (ReferenceEquals(inner, outer)) return true;
        return false;
    }

    // The padding of a scroller moves its content, which the picture of that content knows nothing of.
    private static Point PaddingOf(Control scroller) => PresenterOf(scroller)?.TransformToVisual(scroller).TransformPoint(default) ?? default;

    private static FrameworkElement? PresenterOf(Control scroller) => scroller is ScrollView view ? view.ScrollPresenter
        : VisualTreeHelpers.FindDescendant<ScrollContentPresenter>(scroller);

    // Where the page ends, and how much there is above that.
    private void Place(bool isSettled = false)
    {
        if (!isShown || picture is null || surface is null || arriving is null || scroller is null || host is null || !scroller.IsLoaded) return;
        var at = OnPixels(AtRest(scroller, host, isSettled), host);
        var padding = PaddingOf(scroller);
        var top = place == ScrollEdgePlace.Window ? (float)host.TransformToVisual(null).TransformPoint(default).Y : 0;
        var (inset, soft) = (Inset, SoftHere);
        // They meet on a whole pixel. Were one drawn over the other, see-through cards would have a pale line there.
        var edge = (float)at.Y + inset;
        // Up to the top of the window, or of the panel.
        var height = edge + top;
        if (place == ScrollEdgePlace.Panel) height = Math.Min(height, PanelFade);
        if (height <= 0 || scroller.ActualWidth <= 0) return;

        picture.Offset = new Vector3((float)at.X, edge - height, 0);
        picture.Size = new Vector2((float)scroller.ActualWidth, height);
        picture.Clip ??= picture.Compositor.CreateInsetClip();
        surface.SourceSize = new Vector2((float)scroller.ActualWidth, height + soft + Below + (moving is null ? 0 : MostMoved));
        above = height;
        // Its top stays at that of the window, and its end goes along with the page.
        var moves = Sticky?.Edge ?? (FillsWindow ? null : moving);
        // There the page moves with its edge. Under a header only the edge does.
        var isPageMoved = moves is not null && !FillsWindow;
        var (scroll, scrolled) = scroller is ScrollView view
            ? (view.ScrollPresenter.ExpressionAnimationSources, "scroll.Position.Y")
            : (ElementCompositionPreview.GetScrollViewerManipulationPropertySet((ScrollViewer)scroller), "-scroll.Translation.Y");
        // How far it has come down below the end of the page, or below a bar over it. Until it is there, the page itself is
        // drawn up to its end.
        var grown = $"Clamp({scrolled}, 0, soft) * arriving.Lowered";
        var move = moves is null ? "" : " + moving.Y";
        ExpressionAnimation Follow(string expression)
        {
            var made = picture.Compositor.CreateExpressionAnimation(expression);
            made.SetReferenceParameter("scroll", scroll);
            made.SetReferenceParameter("arriving", arriving);
            made.SetScalarParameter("height", height);
            made.SetScalarParameter("inset", inset);
            made.SetScalarParameter("soft", soft);
            made.SetScalarParameter("length", ShapeHere.Length);
            made.SetScalarParameter("padding", FillsWindow ? 0 : (float)padding.Y);
            if (moves is not null) made.SetReferenceParameter("moving", moves);
            return made;
        }
        var reach = $"Max(0, height{move} + {grown})";
        picture.StartAnimation("Size.Y", Follow(reach));
        foreach (var child in picture.Children)
        {
            if (child is not SpriteVisual { Brush: CompositionMaskBrush { Mask: CompositionLinearGradientBrush fade } }) continue;
            fade.StartAnimation("EndPoint.Y", Follow(reach));
            fade.StartAnimation("StartPoint.Y", Follow($"Max(0, {reach} - length)"));
        }

        var follow = surface.Compositor.CreateExpressionAnimation(
            $"Vector2(0, above + ({scrolled}){(isPageMoved ? " - moving.Y" : "")})");
        if (isPageMoved) follow.SetReferenceParameter("moving", moves);
        foreach (var brush in drawn) brush.Offset = new Vector2((float)padding.X, 0);
        follow.SetScalarParameter("above", edge - (float)(at.Y + padding.Y) - height);
        follow.SetReferenceParameter("scroll", scroll);
        surface.StartAnimation(nameof(surface.SourceOffset), follow);
        // At the top there is only what the blur spreads up from below the edge.
        var appear = surface.Compositor.CreateExpressionAnimation(IsReady ? $"Clamp(({scrolled}) / {ShownFrom}, 0, 1) * arriving.Shown" : "arriving.Shown");
        if (IsReady) appear.SetReferenceParameter("scroll", scroll);
        appear.SetReferenceParameter("arriving", arriving);
        picture.StartAnimation(nameof(picture.Opacity), appear);

        // The page itself is not drawn where this is. The scroll bar of a list goes up to the top of it all the same.
        cutOff = FillsWindow ? scroller : PresenterOf(scroller);
        if (cutOff is null) return;
        var visual = ElementCompositionPreview.GetElementVisual(cutOff);
        if (visual.Clip is not InsetClip clip) visual.Clip = clip = visual.Compositor.CreateInsetClip();
        var bar = $"(inset{(isPageMoved ? "" : move)}) * Clamp(({scrolled}) / {ShownFrom}, 0, 1)";
        clip.StartAnimation(nameof(clip.TopInset), Follow($"Max(0, {bar} + {grown} - padding)"));
    }

    private void Leave()
    {
        if (page is not null)
        {
            page.Loaded -= OnPageLoaded;
            page.SizeChanged -= OnPageSizeChanged;
            if (page is IHubScrolls scrolls) scrolls.ScrollerChanged -= OnScrollerChanged;
        }
        LeaveScroller();
        page = null;
    }

    private void LeaveScroller()
    {
        resting.Stop();
        settled.Stop();
        if (scroller is not null)
        {
            if (scroller is ScrollViewer viewer) viewer.ViewChanged -= OnViewChanged;
            else if (scroller is ScrollView view) view.ViewChanged -= OnViewChanged;
            scroller.SizeChanged -= OnScrollerSizeChanged;
        }
        if (zoom is not null)
        {
            zoom.ViewChangeStarted -= OnZoomChanged;
            zoom.ViewChangeCompleted -= OnZoomChanged;
        }
        if (cutOff is not null) ElementCompositionPreview.GetElementVisual(cutOff).Clip = null;
        if (content is not null) content.BringIntoViewRequested -= OnBringIntoView;
        cutOff = null;
        if (host is not null) ElementCompositionPreview.SetElementChildVisual(host, null);
        // WinUI takes the picture off its host only when it next draws, and one that is disposed by then ends the app. So it
        // is emptied and left to the garbage collector.
        picture?.Children.RemoveAll();
        surface?.Dispose();
        drawn.Clear();
        (host, scroller, content, zoom, picture, surface, arriving, isShown) = (null, null, null, null, null, null, null, false);
    }
}
