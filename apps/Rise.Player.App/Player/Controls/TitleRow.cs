using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;
using Rise.App.Player.Hub;

namespace Rise.App.Player.Controls;

/// <summary>When the buttons of a page are on the same row as its title.</summary>
internal enum ButtonsBesideTitle
{
    /// <summary>Once the page is scrolled down, which leaves more room for what is on it.</summary>
    Automatic,
    Never,
    Always,
}

/// <summary>
/// Moves the buttons at the top of a hub page up beside the title, when the user wants them there and the two fit.
/// Otherwise they stay below it, where the page has them. Those of Cover Flow are always beside it when they fit.
/// </summary>
internal sealed class TitleRow
{
    private const double Gap = 24;
    private const double LeastSpace = 4;
    // Tabs can be scrolled, so they need less room than all of them take.
    private const double LeastTabsWidth = 320;
    // Where the buttons are when they are below the title, the same as the pages have it. This is not read from a page, as
    // that may have been moved up already.
    private const double TopBelowTitle = 56;

    // How far down a page has to be for the buttons to move up. They move back only at the very top.
    private const double ScrolledFrom = 24;
    // The list gets taller by the row that is gone. One with little more in it than fits would be back at its top by that,
    // and the buttons would go up and down for ever.
    private const double LeastToScroll = 160;
    private static readonly TimeSpan MoveTime = TimeSpan.FromMilliseconds(260);
    // One of the two ways the buttons move goes ahead of the other, which takes them around the title, not across it.
    private static readonly (Vector2, Vector2) Ahead = (new(0.15f, 0.75f), new(0.25f, 1));
    private static readonly (Vector2, Vector2) Behind = (new(0.4f, 0), new(0.2f, 1));

    private readonly FrameworkElement header;
    private readonly Func<double> middleOfTitle;
    private readonly CompositionPropertySet moving;
    private UserControl? shown;
    private FrameworkElement? buttons;
    // What of the buttons moves along with the title.
    private readonly List<UIElement> movingButtons = [];
    private Grid? page;
    private Control? scroller;
    private ButtonsBesideTitle when;
    private bool isScrolled;
    private bool wasCoverFlow;
    private long visibilityToken;
    private bool isMoveAsked;

    /// <param name="middleOfTitle">How far below the top of the header the middle of its text is.</param>
    internal TitleRow(FrameworkElement header, Func<double> middleOfTitle)
    {
        this.header = header;
        this.middleOfTitle = middleOfTitle;
        header.SizeChanged += OnSizeChanged;
        moving = ElementCompositionPreview.GetElementVisual(header).Compositor.CreatePropertySet();
        StandStill();
    }

    /// <summary>
    /// How far what is on the page is still drawn from its place, as X for the buttons at the start and Y for all of it.
    /// </summary>
    internal CompositionPropertySet Moving => moving;

    internal ButtonsBesideTitle When
    {
        get => when;
        set
        {
            when = value;
            Place();
        }
    }

    /// <summary>Follows the page that is now on screen, or none when it has no title above it.</summary>
    internal void Follow(UserControl? next)
    {
        if (!ReferenceEquals(next, shown))
        {
            Leave();
            shown = next;
            // Not Parent of the buttons, which is empty until the page is in the window.
            if (next?.Content is Grid grid && (next.FindName("CommandBar") as CommandRow ?? next.FindName("TabRow")) is FrameworkElement found)
            {
                (buttons, page) = (found, grid);
                Bind(page, "Vector3(0, moving.Y, 0)");
                page.SizeChanged += OnPageSizeChanged;
                buttons.SizeChanged += OnSizeChanged;
                visibilityToken = buttons.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
                {
                    Place();
                    FindScroller();
                });
                if (buttons is CommandRow row) row.WidthsChanged += OnWidthsChanged;
                next.Loaded += OnLoaded;
                if (next is IHubScrolls scrolls) scrolls.ScrollerChanged += OnScrollerChanged;
                wasCoverFlow = IsCoverFlow;
                // Where they were when the page was left, so that it does not jump as it comes back.
                isScrolled = buttons.Margin.Left > 0;
                FindScroller();
            }
        }
        Place();
    }

    private bool IsCoverFlow => shown is IHubScrolls { IsCoverFlow: true };

    private void Leave()
    {
        LeaveScroller();
        CompositionTarget.Rendering -= OnRendering;
        (isScrolled, isMoveAsked) = (false, false);
        StandStill();
        if (page is not null) Release(page);
        foreach (var part in movingButtons) Release(part);
        movingButtons.Clear();
        if (page is not null) page.SizeChanged -= OnPageSizeChanged;
        if (buttons is not null)
        {
            buttons.SizeChanged -= OnSizeChanged;
            buttons.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, visibilityToken);
        }
        if (buttons is CommandRow row) row.WidthsChanged -= OnWidthsChanged;
        if (shown is not null) shown.Loaded -= OnLoaded;
        if (shown is IHubScrolls scrolls) scrolls.ScrollerChanged -= OnScrollerChanged;
        (shown, buttons, page) = (null, null, null);
    }

    private void LeaveScroller()
    {
        if (scroller is ScrollViewer viewer) viewer.ViewChanged -= OnViewChanged;
        else if (scroller is ScrollView view) view.ViewChanged -= OnViewChanged;
        scroller = null;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Place();

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Place();
        if (scroller is null) FindScroller();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => FindScroller();

    private void OnScrollerChanged(object? sender, EventArgs e)
    {
        var isCoverFlow = IsCoverFlow;
        var isOther = isCoverFlow != wasCoverFlow;
        wasCoverFlow = isCoverFlow;
        if (isCoverFlow && isOther) Place(isMoving: true);
        // The cards may be scrolled to what was in the middle, and then the buttons stay where they are.
        FindScroller(isMoving: isOther);
    }

    // This is raised while the buttons are measured, when nothing can be moved.
    private void OnWidthsChanged() => header.DispatcherQueue.TryEnqueue(() => Place());

    // The lists have their scrollers only once they have been laid out.
    private void FindScroller(bool isMoving = false) => header.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (shown is not { IsLoaded: true }) return;
        var found = ScrollEdge.ScrollerOf(shown);
        if (!ReferenceEquals(found, scroller))
        {
            LeaveScroller();
            scroller = found;
            if (scroller is ScrollViewer viewer) viewer.ViewChanged += OnViewChanged;
            else if (scroller is ScrollView view) view.ViewChanged += OnViewChanged;
        }
        // A page that is gone back to may still be scrolled down. Its buttons are where they were then.
        var wasScrolled = isScrolled;
        isScrolled = IsScrolledNow;
        if (isMoving || isScrolled != wasScrolled) Place(isMoving);
    });

    private void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) => Update();

    private void OnViewChanged(ScrollView sender, object e) => Update();

    private bool IsScrolledNow
    {
        get
        {
            var (at, most) = scroller switch
            {
                ScrollViewer viewer => (viewer.VerticalOffset, viewer.ScrollableHeight),
                ScrollView view => (view.VerticalOffset, view.ScrollableHeight),
                _ => (0, 0),
            };
            return isScrolled ? at > 1 : at >= ScrolledFrom && most >= LeastToScroll;
        }
    }

    // The new layout and the start of the animation have to be drawn in the same frame, or the page is seen to jump.
    private void Update()
    {
        if (isMoveAsked || IsScrolledNow == isScrolled) return;
        isMoveAsked = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnRendering;
        isMoveAsked = false;
        if (IsScrolledNow == isScrolled) return;
        isScrolled = !isScrolled;
        if (when == ButtonsBesideTitle.Automatic) Place(isMoving: true);
    }

    private void Place(bool isMoving = false)
    {
        if (buttons is null || page is null || page.ActualWidth <= 0) return;
        var start = header.ActualWidth + Gap;
        var isWanted = IsCoverFlow || when == ButtonsBesideTitle.Always || when == ButtonsBesideTitle.Automatic && isScrolled;
        // Without them, as while the library is being read, the rest of the page would end up behind the title.
        var isShown = buttons.Visibility == Visibility.Visible && buttons.ActualHeight > 0;
        var isBeside = isWanted && isShown && header.ActualWidth > 0 &&
            start + ((buttons as CommandRow)?.LeastWidth ?? LeastTabsWidth) <= page.ActualWidth;

        // The taller of the two, should a font need more room for the title than the pages leave.
        var top = Math.Max(TopBelowTitle, header.ActualHeight + LeastSpace);
        var margin = new Thickness();
        if (isBeside)
        {
            top = middleOfTitle() - buttons.ActualHeight / 2;
            margin = new Thickness(start, 0, 0, Math.Max(0, header.ActualHeight - top - buttons.ActualHeight));
        }
        var pageMargin = page.Margin;
        var (left, before) = (buttons.Margin.Left, pageMargin.Top);
        // The rows above the buttons are empty, but there is space between them.
        pageMargin.Top = top - Grid.GetRow(buttons) * page.RowSpacing;
        if (buttons.Margin != margin) buttons.Margin = margin;
        if (page.Margin == pageMargin) return;
        page.Margin = pageMargin;
        if (isMoving && Motion.IsOn) Move((float)(left - margin.Left), (float)(before - pageMargin.Top), isBeside);
    }

    // Those at the end of the row stay where they are.
    private IEnumerable<UIElement> StartButtons => buttons switch
    {
        CommandRow { Children: { Count: > 0 } children } => [children[0]],
        Grid { ColumnDefinitions.Count: > 1 } row => row.Children.OfType<FrameworkElement>().Where(part => Grid.GetColumn(part) < row.ColumnDefinitions.Count - 1),
        { } other => [other],
        _ => [],
    };

    // The page is in its new place already. It is drawn from where it was, and moves from there. That may be on the way
    // back from a move that had not ended yet.
    private void Move(float x, float y, bool isUp)
    {
        foreach (var part in StartButtons)
        {
            if (movingButtons.Contains(part)) continue;
            movingButtons.Add(part);
            Bind(part, "Vector3(moving.X, 0, 0)");
        }
        Start("X", x, isUp ? Ahead : Behind);
        Start("Y", y, isUp ? Behind : Ahead);

        void Start(string way, float by, (Vector2, Vector2) curve)
        {
            var move = moving.Compositor.CreateScalarKeyFrameAnimation();
            move.InsertExpressionKeyFrame(0, "this.StartingValue + by");
            move.InsertKeyFrame(1, 0, moving.Compositor.CreateCubicBezierEasingFunction(curve.Item1, curve.Item2));
            move.SetScalarParameter("by", by);
            move.Duration = MoveTime;
            moving.StartAnimation(way, move);
        }
    }

    private void StandStill()
    {
        moving.InsertScalar("X", 0);
        moving.InsertScalar("Y", 0);
    }

    private void Bind(UIElement element, string place)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var follow = moving.Compositor.CreateExpressionAnimation(place);
        follow.SetReferenceParameter("moving", moving);
        ElementCompositionPreview.GetElementVisual(element).StartAnimation("Translation", follow);
    }

    private static void Release(UIElement element)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Translation");
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
    }
}
