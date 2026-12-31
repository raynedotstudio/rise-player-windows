using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player.Controls;

/// <summary>A page with a <see cref="StickyHeader"/>.</summary>
internal interface IHasStickyHeader
{
    StickyHeader Sticky { get; }
}

/// <summary>
/// The cover, title and buttons of an album, playlist or artist, on one line where other pages have their title. As the
/// page is scrolled, those at its top shrink and move along with that until they are where these are, and these are shown
/// in their place from there on.
/// </summary>
public sealed partial class StickyHeader : Grid
{
    /// <summary>How far down the window the page goes on behind this, before and after it is shown.</summary>
    internal const double EdgeBefore = 60;
    internal const double EdgeAfter = 108 + ScrollEdge.Soft;

    // As on the other pages: the title starts this far down the window, and this is where the middle of its text is.
    private const double Top = 56;
    private const double Middle = 24;
    private const double TitleSize = 32;
    private const double CoverSize = 36;
    private const double LogoWidth = 240;
    private const double CapitalHeight = 0.7;
    private const double LeastTitleWidth = 72;
    private const double LeastTravel = 40;

    // Up or down, all go straight to their place as the page is scrolled. The sideways moves are done before that, so that
    // the buttons come up beside the title and not through it.
    private const double AcrossBy = 0.65;
    // The lines under the title have faded away after this much, before they are up to it.
    private const double OthersRoom = 28;
    // By then, the buttons that do not come along have.
    private const double LeftOutBy = 0.5;
    // How much further the page is scrolled while what only the bar has fades in.
    private const double FadeInRoom = 24;
    private const string Part = "Clamp(-scroll.Translation.Y / travel, 0, 1)";
    private const string AcrossPart = $"Clamp({Part} / 0.65, 0, 1)";
    private const string Across = $"({AcrossPart} * {AcrossPart} * (3 - 2 * {AcrossPart}))";
    private const string IsAtEnd = "(-scroll.Translation.Y >= travel - 0.5)";

    private readonly Border coverHost = new() { Width = CoverSize, Height = CoverSize, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly TextBlock title = new() { FontSize = TitleSize, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Top };
    private readonly Image logo = new() { MaxHeight = CoverSize, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly CommandRow commands = new() { IsPacked = true, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly List<(ContentControl From, Control Copy)> buttons = [];
    // Those of the page that are not where the bar has them: on a second line, or in its menu.
    private readonly HashSet<ContentControl> leftOut = [];
    private readonly CompositionPropertySet edge;
    private readonly TranslateTransform buttonsMove = new();

    private FrameworkElement hero = null!;
    private FrameworkElement titleView = null!;
    private TextBlock pageTitle = null!;
    private Panel pageButtons = null!;
    private Border? cover;
    private Image? pageLogo;
    private UIElement[] others = [];
    private ScrollViewer? scroller;
    private CompositionVisualSurface? surface;
    private double travel;
    private double buttonsBy;
    private double buttonsDownBy;
    private bool isPlaceAsked;
    private bool isShown;

    public StickyHeader()
    {
        Height = 48;
        VerticalAlignment = VerticalAlignment.Top;
        IsHitTestVisible = false;
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        SetColumn(title, 1);
        SetColumn(logo, 1);
        SetColumn(commands, 2);
        Children.Add(coverHost);
        Children.Add(title);
        Children.Add(logo);
        Children.Add(commands);
        var visual = ElementCompositionPreview.GetElementVisual(this);
        visual.Opacity = 0;
        edge = visual.Compositor.CreatePropertySet();
        edge.InsertScalar("Y", (float)(EdgeBefore - EdgeAfter));
        SizeChanged += (_, _) => AskToPlace();
        title.SizeChanged += (_, _) => AskToPlace();
        logo.SizeChanged += (_, _) => AskToPlace();
        commands.WidthsChanged += AskToPlace;
    }

    /// <summary>Has as Y how far the edge the page goes on behind still is from <see cref="EdgeAfter"/>.</summary>
    internal CompositionPropertySet Edge => edge;

    /// <param name="hero">What scrolls away at the top of the page, down to the bottom of its cover and buttons.</param>
    /// <param name="titleView">What holds the title and makes it fit.</param>
    /// <param name="logo">What the page can show instead of the title.</param>
    /// <param name="others">What fades away as the rest moves.</param>
    internal void Attach(FrameworkElement hero, FrameworkElement titleView, TextBlock pageTitle, Panel pageButtons, Border? cover, Image? logo, params UIElement[] others)
    {
        (this.hero, this.titleView, this.pageTitle, this.pageButtons, this.cover, this.others) = (hero, titleView, pageTitle, pageButtons, cover, others);
        pageLogo = logo;
        title.Foreground = pageTitle.Foreground;
        title.Text = pageTitle.Text;
        pageTitle.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => title.Text = pageTitle.Text);
        pageButtons.RenderTransform = buttonsMove;
        CopyButtons();
        foreach (var part in new FrameworkElement?[] { hero, titleView, pageButtons, cover, logo })
            if (part is not null) part.SizeChanged += (_, _) => AskToPlace();
        pageButtons.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => AskToPlace());
        cover?.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => AskToPlace());
        logo?.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => AskToPlace());
        logo?.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => AskToPlace());
    }

    /// <summary>Follows the page's scroller, which a list only has once it is shown.</summary>
    internal void Follow(ScrollViewer scroller)
    {
        if (ReferenceEquals(this.scroller, scroller)) return;
        this.scroller = scroller;
        scroller.ViewChanged += (_, _) => Update();
        AskToPlace();
    }

    // The first of the page's buttons play something. They stay together at the start, and the rest can go into a menu.
    private void CopyButtons()
    {
        var first = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        commands.Children.Add(first);
        foreach (var from in pageButtons.Children.OfType<ContentControl>())
        {
            var copy = CopyOf(from);
            buttons.Add((from, copy));
            // The row hides what does not fit by itself, apart from what the page hides.
            if (from is SplitButton or Button && commands.Children.Count == 1 && !HasFlyout(from)) first.Children.Add(copy);
            else commands.Children.Add(new Grid { Children = { copy } });
        }
        SetReachable(false);
    }

    private static bool HasFlyout(ContentControl button) => button is DropDownButton or Button { Flyout: not null };

    private static Control CopyOf(ContentControl from)
    {
        ContentControl copy = from switch
        {
            SplitButton => new SplitButton(),
            DropDownButton => new DropDownButton(),
            _ => new Button(),
        };
        copy.Content = CopyOfContent(from.Content);
        AutomationProperties.SetName(copy, AutomationProperties.GetName(from));
        if (ToolTipService.GetToolTip(from) is string tip) ToolTipService.SetToolTip(copy, tip);
        // The flyouts are set by the page, some of them later on. One can belong to both buttons.
        if (copy is SplitButton split)
        {
            Follow(from, SplitButton.FlyoutProperty, () => split.Flyout = ((SplitButton)from).Flyout);
            split.Click += (_, _) => Press(from);
        }
        else if (copy is Button button)
        {
            Follow(from, Button.FlyoutProperty, () => button.Flyout = ((Button)from).Flyout);
            button.Click += (_, _) =>
            {
                if (button.Flyout is null) Press(from);
            };
        }
        Follow(from, VisibilityProperty, () => copy.Visibility = from.Visibility);
        Follow(from, Control.IsEnabledProperty, () => copy.IsEnabled = from.IsEnabled);
        return copy;

        static void Follow(DependencyObject from, DependencyProperty property, Action apply)
        {
            apply();
            from.RegisterPropertyChangedCallback(property, (_, _) => apply());
        }
    }

    private static object? CopyOfContent(object? content)
    {
        switch (content)
        {
            case Panel panel:
                var copy = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                foreach (var part in panel.Children)
                    if (CopyOfContent(part) is UIElement inner) copy.Children.Add(inner);
                return copy;
            case FontIcon icon:
                return new FontIcon { Glyph = icon.Glyph, FontSize = icon.FontSize, FontFamily = icon.FontFamily };
            case TextBlock text:
                return new TextBlock { Text = string.Concat(text.Inlines.OfType<Run>().Select(run => run.Text)) is { Length: > 0 } all ? all : text.Text };
            default:
                return content as string;
        }
    }

    private static void Press(ContentControl button)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
        if (button.IsEnabled && peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
    }

    // This may be raised while something is measured, and several of these change at once.
    private void AskToPlace()
    {
        if (isPlaceAsked) return;
        isPlaceAsked = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            isPlaceAsked = false;
            Place();
        });
    }

    private void Place()
    {
        if (scroller is not { IsLoaded: true } || ActualWidth <= 0 || hero.ActualHeight <= 0) return;
        var hasCover = cover is { Visibility: Visibility.Visible, ActualWidth: > 0 };
        coverHost.Visibility = hasCover ? Visibility.Visible : Visibility.Collapsed;
        var coverWidth = hasCover ? CoverSize + coverHost.Margin.Right : 0;
        var hasLogo = pageLogo is { Visibility: Visibility.Visible, ActualWidth: > 0 };
        logo.Source = hasLogo ? pageLogo!.Source : null;
        logo.Visibility = hasLogo ? Visibility.Visible : Visibility.Collapsed;
        title.Visibility = hasLogo ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(logo, title.Text);
        title.MaxWidth = Math.Max(LeastTitleWidth, ActualWidth - coverWidth - commands.Margin.Left - commands.LeastWidth);
        logo.MaxWidth = Math.Min(LogoWidth, title.MaxWidth);
        title.Margin = new Thickness(0, Middle - MiddleOf(title), 0, -Height);
        UpdateLayout();
        commands.Fit();

        // From here on in the page, whose top is that of the window.
        travel = Math.Max(LeastTravel, OffsetOf(hero).Y + hero.ActualHeight - (Top + Middle + CoverSize / 2));
        var fromLeft = OffsetOf(this).X;
        var fit = pageTitle.ActualWidth > 0 ? titleView.ActualWidth / pageTitle.ActualWidth : 1;
        var titleAt = OffsetOf(titleView);
        var middle = MiddleOf(pageTitle) * fit;

        var scroll = ElementCompositionPreview.GetScrollViewerManipulationPropertySet(scroller);
        var compositor = scroll.Compositor;
        ExpressionAnimation Make(string expression, params (string Name, double Value)[] values)
        {
            var made = compositor.CreateExpressionAnimation(expression);
            made.SetReferenceParameter("scroll", scroll);
            made.SetScalarParameter("travel", (float)travel);
            foreach (var (name, value) in values) made.SetScalarParameter(name, (float)value);
            return made;
        }
        void Start(UIElement element, string target, ExpressionAnimation animation)
        {
            animation.Target = target;
            element.StartAnimation(animation);
        }

        ElementCompositionPreview.GetElementVisual(this).StartAnimation(nameof(Visual.Opacity), Make($"{IsAtEnd} ? 1 : 0"));
        edge.StartAnimation("Y", Make("-room * (1 - Clamp((-scroll.Translation.Y - travel) / room, 0, 1))", ("room", EdgeAfter - EdgeBefore)));

        if (hasLogo)
        {
            var at = OffsetOf(pageLogo!);
            var half = pageLogo!.ActualHeight / 2;
            pageLogo.CenterPoint = new Vector3(0, (float)half, 0);
            Start(pageLogo, "Scale", Make($"Vector3(1 + (size - 1) * {Across}, 1 + (size - 1) * {Across}, 1)", ("size", logo.ActualWidth / pageLogo.ActualWidth)));
            Start(pageLogo, "Translation", Make($"Vector3(x * {Across}, y * {Part}, 0)",
                ("x", fromLeft + coverWidth - at.X), ("y", Top + Middle - (at.Y + half - travel))));
            Start(pageLogo, "Opacity", Make($"{IsAtEnd} ? 0 : 1"));
        }
        else if (fit > 0)
        {
            titleView.CenterPoint = new Vector3(0, (float)middle, 0);
            Start(titleView, "Scale", Make($"Vector3(1 + (size - 1) * {Across}, 1 + (size - 1) * {Across}, 1)", ("size", TitleSize / (pageTitle.FontSize * fit))));
            Start(titleView, "Translation", Make($"Vector3(x * {Across}, y * {Part}, 0)",
                ("x", fromLeft + coverWidth - titleAt.X), ("y", Top + Middle - (titleAt.Y + middle - travel))));
            Start(titleView, "Opacity", Make($"{IsAtEnd} ? 0 : 1"));
        }
        if (cover is not null && hasCover)
        {
            cover.CenterPoint = new Vector3(0, (float)cover.ActualHeight, 0);
            Start(cover, "Scale", Make($"Vector3(1 + (size - 1) * {Across}, 1 + (size - 1) * {Across}, 1)", ("size", CoverSize / cover.ActualWidth)));
            Start(cover, "Opacity", Make($"{IsAtEnd} ? 0 : 1"));
            ShowCover(cover);
        }
        foreach (var other in others) Start(other, "Opacity", Make("shown * (1 - Clamp(-scroll.Translation.Y / room, 0, 1))", ("shown", other.Opacity), ("room", OthersRoom)));
        Start(pageButtons, "Opacity", Make($"{IsAtEnd} ? 0 : 1"));

        var buttonsAt = OffsetOf(pageButtons);
        buttonsBy = fromLeft + OffsetIn(commands, this).X - buttonsAt.X;
        // They can be on several lines, of which the first is the one that stays.
        var line = buttons.Select(button => button.From).FirstOrDefault(from => from.Visibility == Visibility.Visible);
        var (lineTop, lineHeight) = line is null ? (0, pageButtons.ActualHeight) : (line.ActualOffset.Y, line.ActualHeight);
        buttonsDownBy = Top + Middle - (buttonsAt.Y + lineTop + lineHeight / 2 - travel);

        leftOut.Clear();
        foreach (var (from, copy) in buttons)
        {
            var isInMenu = copy.Parent is Grid { Visibility: Visibility.Collapsed };
            var isLeftOut = isInMenu || from.ActualOffset.Y > lineTop + 1;
            if (isLeftOut) leftOut.Add(from);
            Start(from, "Opacity", Make($"1 - gone * Clamp({Part} / by, 0, 1)", ("gone", isLeftOut ? 1 : 0), ("by", LeftOutBy)));
            FadeIn(copy, isLeftOut);
        }
        // The button itself is faded by its row.
        if (commands.More.Content is UIElement icon) FadeIn(icon, true);
        Update();

        void FadeIn(UIElement element, bool isNew) =>
            Start(element, "Opacity", Make("1 - added * (1 - Clamp((-scroll.Translation.Y - travel) / room, 0, 1))", ("added", isNew ? 1 : 0), ("room", FadeInRoom)));
    }

    // The same picture as the page's own, with whatever is on it: motion art, or the covers of a playlist.
    private void ShowCover(Border from)
    {
        if (from.Child is not { } picture) return;
        if (surface is null)
        {
            var source = ElementCompositionPreview.GetElementVisual(picture);
            var compositor = source.Compositor;
            surface = compositor.CreateVisualSurface();
            surface.SourceVisual = source;
            var brush = compositor.CreateSurfaceBrush(surface);
            brush.Stretch = CompositionStretch.UniformToFill;
            var shape = compositor.CreateRoundedRectangleGeometry();
            shape.Size = new Vector2((float)CoverSize);
            shape.CornerRadius = new Vector2((float)Math.Min(4, from.CornerRadius.TopLeft));
            var sprite = compositor.CreateSpriteVisual();
            sprite.Size = shape.Size;
            sprite.Brush = brush;
            sprite.Clip = compositor.CreateGeometricClip(shape);
            ElementCompositionPreview.SetElementChildVisual(coverHost, sprite);
        }
        surface.SourceSize = picture.ActualSize;
    }

    // The buttons can be clicked on their way, which has to be where they are seen.
    private void Update()
    {
        if (scroller is null || travel <= 0) return;
        var part = Math.Clamp(scroller.VerticalOffset / travel, 0, 1);
        buttonsMove.X = buttonsBy * Ease(part / AcrossBy);
        buttonsMove.Y = buttonsDownBy * part;
        foreach (var other in others) other.IsHitTestVisible = scroller.VerticalOffset < OthersRoom;
        foreach (var (from, _) in buttons) from.IsHitTestVisible = part < LeftOutBy || !leftOut.Contains(from);

        var now = scroller.VerticalOffset >= travel - 0.5;
        if (now == isShown) return;
        isShown = now;
        IsHitTestVisible = now;
        SetReachable(now);
    }

    private static double Ease(double value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }

    // It is laid out all the time, but neither the keyboard nor a screen reader should come to it before it is shown.
    private void SetReachable(bool value)
    {
        var view = value ? AccessibilityView.Content : AccessibilityView.Raw;
        AutomationProperties.SetAccessibilityView(title, view);
        AutomationProperties.SetAccessibilityView(logo, view);
        foreach (var button in buttons.Select(button => button.Copy).Append(commands.More))
        {
            button.IsTabStop = value;
            AutomationProperties.SetAccessibilityView(button, view);
        }
    }

    private static double MiddleOf(TextBlock text) => text.BaselineOffset - text.FontSize * CapitalHeight / 2;

    // Where the layout has something on the page when that is not scrolled, without what it is moved by. Counted from the
    // top of the window, which the page starts above this by as much as this is down it.
    private Vector2 OffsetOf(UIElement element) => OffsetIn(element, (UIElement?)VisualTreeHelper.GetParent(this)) + new Vector2(0, (float)Top);

    private static Vector2 OffsetIn(UIElement element, UIElement? outer)
    {
        var at = Vector2.Zero;
        for (UIElement? next = element; next is not null && !ReferenceEquals(next, outer); next = VisualTreeHelper.GetParent(next) as UIElement)
        {
            // How far it is scrolled is in the offset of what is right inside the scroller.
            if (VisualTreeHelper.GetParent(next) is ScrollContentPresenter) continue;
            at += new Vector2(next.ActualOffset.X, next.ActualOffset.Y);
        }
        return at;
    }
}
