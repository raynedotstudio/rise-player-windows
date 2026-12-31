using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player.Controls;

/// <summary>
/// Applies a bottom margin inside a hub page's scrollable content so the floating HubMediaBar
/// overlays content while scrolling but never covers the last items when scrolled to the bottom.
/// </summary>
internal static class HubScrollInset
{
    private static readonly DependencyProperty AppliedInsetProperty = DependencyProperty.RegisterAttached(
        "AppliedInset",
        typeof(double),
        typeof(HubScrollInset),
        new PropertyMetadata(0d));

    private static readonly DependencyProperty WantedInsetProperty = DependencyProperty.RegisterAttached(
        "WantedInset",
        typeof(double),
        typeof(HubScrollInset),
        new PropertyMetadata(0d));

    /// <summary>For a page that shows its items in another list or view now.</summary>
    internal static void Again(FrameworkElement page) => Apply(page, (double)page.GetValue(WantedInsetProperty));

    internal static void Apply(object? page, double bottomInset)
    {
        if (page is not DependencyObject root) return;
        root.SetValue(WantedInsetProperty, bottomInset);
        if (FindDescendant<CoverFlowView>(root, static _ => true) is { } flow)
        {
            flow.BottomInset = bottomInset;
            // It can have another page in it, whose list is not this page's.
            if (flow.Visibility == Visibility.Visible) return;
        }

        var target = FindScrollTarget(root);
        if (target is null)
        {
            if (page is FrameworkElement fe && !fe.IsLoaded)
            {
                void OnLoaded(object sender, RoutedEventArgs e)
                {
                    fe.Loaded -= OnLoaded;
                    Apply(fe, bottomInset);
                }
                fe.Loaded += OnLoaded;
            }
            return;
        }

        var previousInset = (double)target.GetValue(AppliedInsetProperty);
        if (Math.Abs(previousInset - bottomInset) < 0.1) return;

        var margin = target.Margin;
        var baseBottom = Math.Max(0, margin.Bottom - previousInset);
        target.Margin = new Thickness(margin.Left, margin.Top, margin.Right, baseBottom + bottomInset);
        target.SetValue(AppliedInsetProperty, bottomInset);
    }

    private static FrameworkElement? FindScrollTarget(DependencyObject root)
    {
        if (root is SettingsView settings)
            return settings.ContentFrame;

        if (FindDescendant<ListViewBase>(root, static lv => lv.Name is "ZoomedInList" or "ItemList") is { } list)
            return FooterOf(list);

        var scroll = FindDescendant<ScrollViewer>(root, static sv =>
            sv.VerticalScrollMode != ScrollMode.Disabled &&
            sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled &&
            sv.Content is Panel);
        if (scroll?.Content is FrameworkElement content) return content;

        // Home and Playlists have one list that scrolls by itself.
        return FindDescendant<ListViewBase>(root, static lv => lv is ListView or GridView) is { } only ? FooterOf(only) : null;
    }

    private static FrameworkElement FooterOf(ListViewBase list)
    {
        if (list.Footer is FrameworkElement footer) return footer;
        footer = new Border();
        list.Footer = footer;
        return footer;
    }

    private static T? FindDescendant<T>(DependencyObject parent, Func<T, bool> predicate) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match && predicate(match)) return match;
            // Rows and cards have nothing of the kind, and there can be hundreds.
            if (child is ListViewBase) continue;
            if (FindDescendant(child, predicate) is { } nested) return nested;
        }
        return null;
    }
}
