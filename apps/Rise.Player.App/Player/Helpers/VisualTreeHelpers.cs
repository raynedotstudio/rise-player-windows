using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player.Helpers;

internal static class VisualTreeHelpers
{
    internal static T? FindAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (var above = VisualTreeHelper.GetParent(element); above is not null; above = VisualTreeHelper.GetParent(above))
            if (above is T found) return found;
        return null;
    }

    internal static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject =>
        FindDescendant<T>(root, _ => true);

    internal static T? FindDescendant<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && predicate(typed)) return typed;
            if (FindDescendant(child, predicate) is { } nested) return nested;
        }
        return null;
    }

    /// <summary>Like <see cref="FindDescendant{T}(DependencyObject, Func{T, bool})"/>, without looking inside lists.</summary>
    internal static T? FindAroundLists<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed && predicate(typed)) return typed;
            if (child is not ListViewBase && FindAroundLists(child, predicate) is { } nested) return nested;
        }
        return null;
    }
}
