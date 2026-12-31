using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Helpers;
using Rise.App.Player.Services;
using Windows.Foundation;

namespace Rise.App.Player.Controls;

/// <summary>
/// The buttons at the top of a page, on one line. The first child, with what the page is mainly for, stays at the start.
/// The others, which choose how the page is shown, are at the end. Those that do not fit are in a menu there instead.
/// </summary>
public sealed partial class CommandRow : Panel
{
    private const double Spacing = 8;
    private const double MoreWidth = 40;
    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(200);

    private readonly Button more;
    private readonly MenuFlyout menu = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
    // How wide each child was when it was last shown.
    private readonly Dictionary<UIElement, double> widths = [];
    private bool isFitAsked;

    public CommandRow()
    {
        more = new Button
        {
            Width = MoreWidth,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            Content = MenuIcons.Create(Icons.Options),
            Visibility = Visibility.Collapsed,
            // As tall as the others, which its icon alone does not make it.
            VerticalAlignment = VerticalAlignment.Stretch,
            Flyout = menu,
        };
        var name = Strings.Get("Hub_MoreOptions");
        AutomationProperties.SetName(more, name);
        ToolTipService.SetToolTip(more, name);
        menu.Opening += (_, _) => FillMenu();
        Loaded += (_, _) =>
        {
            // The children written in the page are only there by now, and this one goes after them.
            if (!Children.Contains(more)) Children.Add(more);
            Fit();
        };
        SizeChanged += (_, _) => Fit();
    }

    /// <summary>Whether the others come right after the first instead of at the end.</summary>
    internal bool IsPacked { get; init; }

    internal Button More => more;

    /// <summary>The least room this needs, with all it can in the menu.</summary>
    internal double LeastWidth => Children.FirstOrDefault() is { } first ? WidthOf(first) + (Ends.Any() ? Spacing + MoreWidth : 0) : 0;

    /// <summary>Raised while this is measured, so nothing may be laid out in answer to it.</summary>
    internal event Action? WidthsChanged;

    // Without those that have nothing in them just now.
    private IEnumerable<UIElement> Ends => Children.Skip(1).Where(child => !ReferenceEquals(child, more) && WidthOf(child) > 0);

    private double WidthOf(UIElement child) => widths.GetValueOrDefault(child);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0;
        double height = 0;
        var isChanged = false;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            var size = child.DesiredSize;
            height = Math.Max(height, size.Height);
            if (size.Width > 0) width += (width > 0 ? Spacing : 0) + size.Width;
            if (ReferenceEquals(child, more) || WidthOf(child) == size.Width) continue;
            widths[child] = size.Width;
            isChanged = true;
        }
        if (isChanged)
        {
            WidthsChanged?.Invoke();
            AskToFit();
        }
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var shown = Children.Where(child => child.Visibility == Visibility.Visible).ToArray();
        var first = Children.FirstOrDefault();
        var ends = shown.Where(child => !ReferenceEquals(child, first) && child.DesiredSize.Width > 0).ToArray();
        double x = 0;
        if (first is not null && shown.Contains(first))
        {
            first.Arrange(new Rect(0, 0, first.DesiredSize.Width, finalSize.Height));
            x = first.DesiredSize.Width + Spacing;
        }
        // Never over the first, even for the moment before the ones that do not fit are put in the menu.
        if (!IsPacked) x = Math.Max(x, finalSize.Width - ends.Sum(child => child.DesiredSize.Width) - Spacing * Math.Max(0, ends.Length - 1));
        foreach (var child in ends)
        {
            child.Arrange(new Rect(x, 0, child.DesiredSize.Width, finalSize.Height));
            x += child.DesiredSize.Width + Spacing;
        }
        return finalSize;
    }

    // Children cannot be shown or hidden while they are measured.
    private void AskToFit()
    {
        if (isFitAsked) return;
        isFitAsked = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            isFitAsked = false;
            Fit();
        });
    }

    // The last ones go into the menu first.
    internal void Fit()
    {
        if (ActualWidth <= 0 || Children.FirstOrDefault() is not { } first) return;
        var ends = Ends.ToArray();
        var room = ActualWidth - WidthOf(first) + 0.5;
        var isAllShown = ends.Sum(child => Spacing + WidthOf(child)) <= room;
        if (!isAllShown) room -= Spacing + MoreWidth;
        var fits = true;
        foreach (var child in ends)
        {
            room -= Spacing + WidthOf(child);
            fits &= isAllShown || room >= 0;
            Show(child, fits);
        }
        Show(more, !isAllShown);

        static void Show(UIElement child, bool isShown)
        {
            var visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
            if (child.Visibility == visibility) return;
            child.Visibility = visibility;
            if (!isShown || !Motion.IsOn) return;
            var visual = ElementCompositionPreview.GetElementVisual(child);
            var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1);
            fade.Duration = FadeTime;
            visual.StartAnimation(nameof(visual.Opacity), fade);
        }
    }

    private void FillMenu()
    {
        menu.Items.Clear();
        foreach (var child in Ends.Where(child => child.Visibility == Visibility.Collapsed)) AddToMenu(child);
    }

    private void AddToMenu(UIElement child)
    {
        switch (child)
        {
            // Only there so that the page can hide what is in it by itself.
            case Panel holder:
                foreach (var inner in holder.Children.Where(inner => inner.Visibility == Visibility.Visible)) AddToMenu(inner);
                break;
            case DropDownButton { Flyout: MenuFlyout own } button:
                (own as PageMenu)?.Prepare();
                var (glyph, text) = LabelOf(button);
                var sub = new MenuFlyoutSubItem { Text = text, Icon = glyph is null ? null : MenuIcons.Create(glyph) };
                foreach (var item in own.Items) sub.Items.Add(CopyOf(item, own.Items));
                menu.Items.Add(sub);
                break;
            case Button button:
                var (icon, name) = LabelOf(button);
                var entry = new MenuFlyoutItem { Text = name, Icon = icon is null ? null : MenuIcons.Create(icon), IsEnabled = button.IsEnabled };
                entry.Click += (_, _) =>
                {
                    if (button.Flyout is { } flyout) DispatcherQueue.TryEnqueue(() => flyout.ShowAt(more));
                    else Press(button);
                };
                menu.Items.Add(entry);
                break;
            case Selector choice:
                AddChoices(choice);
                break;
        }
    }

    // An item stays attached to the menu it was last shown in, even after that has closed, and showing it in another one
    // ends the app. So these are copies, and choosing one chooses the item itself.
    private static MenuFlyoutItemBase CopyOf(MenuFlyoutItemBase item, IList<MenuFlyoutItemBase> siblings)
    {
        MenuFlyoutItemBase copy;
        switch (item)
        {
            case MenuFlyoutSubItem from:
                var sub = new MenuFlyoutSubItem { Text = from.Text, Icon = CopyOf(from.Icon) };
                foreach (var inner in from.Items) sub.Items.Add(CopyOf(inner, from.Items));
                copy = sub;
                break;
            case MenuFlyoutItem from:
                var entry = from switch
                {
                    // The group is that of the copies, or they would uncheck the items themselves.
                    RadioMenuFlyoutItem radio => new RadioMenuFlyoutItem { GroupName = "CommandRow" + radio.GroupName, IsChecked = radio.IsChecked },
                    ToggleMenuFlyoutItem toggle => new ToggleMenuFlyoutItem { IsChecked = toggle.IsChecked },
                    _ => new MenuFlyoutItem(),
                };
                (entry.Text, entry.Icon) = (from.Text, CopyOf(from.Icon));
                entry.Click += (_, _) => Choose(from, siblings);
                copy = entry;
                break;
            default:
                copy = new MenuFlyoutSeparator();
                break;
        }
        (copy.IsEnabled, copy.Visibility) = (item.IsEnabled, item.Visibility);
        return copy;
    }

    private static FontIcon? CopyOf(IconElement? icon) =>
        icon is FontIcon font ? new FontIcon { Glyph = font.Glyph, FontFamily = font.FontFamily, FontSize = font.FontSize } : null;

    // The same as a click on it, which has no method of its own.
    private static void Choose(MenuFlyoutItem item, IList<MenuFlyoutItemBase> siblings)
    {
        // Those of a group find each other only while they are on screen.
        if (item is RadioMenuFlyoutItem chosen)
        {
            foreach (var other in siblings.OfType<RadioMenuFlyoutItem>())
                if (!ReferenceEquals(other, chosen) && other.GroupName == chosen.GroupName) other.IsChecked = false;
        }
        Press(item);
    }

    private static void Press(UIElement element)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(element);
        if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle) toggle.Toggle();
        else if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
    }

    // The icon and text on the button, or its tooltip where it has only an icon.
    private static (string? Glyph, string Text) LabelOf(Button button)
    {
        var parts = button.Content is Panel panel ? panel.Children.ToArray() : [button.Content as UIElement];
        // Part of the text is what is chosen, in a run of its own.
        var text = parts.OfType<TextBlock>().FirstOrDefault() is { } label
            ? string.Concat(label.Inlines.OfType<Run>().Select(run => run.Text)).Trim()
            : null;
        text ??= button.Content as string;
        return (parts.OfType<FontIcon>().FirstOrDefault()?.Glyph, text ?? ToolTipService.GetToolTip(button) as string ?? string.Empty);
    }

    // A switch with a few icons to choose from.
    private void AddChoices(Selector choice)
    {
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        for (var i = 0; i < choice.Items.Count; i++)
        {
            if (choice.Items[i] is not ContentControl option) continue;
            var index = i;
            var item = new RadioMenuFlyoutItem
            {
                Text = ToolTipService.GetToolTip(option) as string ?? AutomationProperties.GetName(option),
                GroupName = "CommandRowChoice",
                IsChecked = choice.SelectedIndex == i,
                // One that is drawn is made anew by its template.
                Icon = option.ContentTemplate?.LoadContent() as IconElement
                    ?? (option.Content is string { Length: > 0 } glyph ? new FontIcon { Glyph = glyph, FontFamily = option.FontFamily } : null),
            };
            item.Click += (_, _) => choice.SelectedIndex = index;
            menu.Items.Add(item);
        }
    }
}
