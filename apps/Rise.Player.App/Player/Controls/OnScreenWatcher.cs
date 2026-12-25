using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Controls;

namespace Rise.App.Player;

/// <summary>
/// Tells when an element starts or stops being on screen: in the live tree, with every element above it visible, in a
/// window that is not minimised, on a page that now playing does not cover. An element on a collapsed page stays loaded, so Loaded and Unloaded alone would leave
/// video decoding behind other pages.
/// </summary>
internal sealed class OnScreenWatcher : IDisposable
{
    private readonly FrameworkElement element;
    private readonly Action changed;
    private readonly List<(DependencyObject Element, long Token)> watched = new();
    private XamlRoot? root;

    /// <summary>Create this before the element loads: the first change it can tell of is that it has.</summary>
    public OnScreenWatcher(FrameworkElement element, Action changed)
    {
        this.element = element;
        this.changed = changed;
        element.Loaded += OnLoaded;
        element.Unloaded += OnUnloaded;
    }

    public bool IsOnScreen { get; private set; }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        StopWatching();
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            watched.Add((current, current.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => Update())));
        root = element.XamlRoot;
        if (root is not null) root.Changed += OnRootChanged;
        RestingList.CoveredChanged += Update;
        Update();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        // A moved element is unloaded from its old place after it has loaded in the new one.
        if (element.IsLoaded) return;
        StopWatching();
        Update();
    }

    private void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Update();

    private void Update()
    {
        var onScreen = element.IsLoaded && root is { IsHostVisible: true } && watched.TrueForAll(
            item => item.Element is not UIElement { Visibility: not Visibility.Visible }) && !RestingList.IsCovered(element);
        if (onScreen == IsOnScreen) return;
        IsOnScreen = onScreen;
        changed();
    }

    private void StopWatching()
    {
        foreach (var (item, token) in watched)
            item.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
        watched.Clear();
        if (root is not null) root.Changed -= OnRootChanged;
        RestingList.CoveredChanged -= Update;
        root = null;
    }

    public void Dispose()
    {
        element.Loaded -= OnLoaded;
        element.Unloaded -= OnUnloaded;
        StopWatching();
        IsOnScreen = false;
    }
}
