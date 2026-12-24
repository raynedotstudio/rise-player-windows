using System;
using System.Numerics;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.UI.ViewManagement;
using Rise.App.Player.Helpers;

namespace Rise.App.Player.Controls;

/// <summary>
/// Shows a sidebar's grabber only while the sidebar or its edge is pointed at, dragged, or reached by keyboard. It
/// fades in and grows to its full length, and fades out again. The edge can still be dragged when the grabber is hidden.
/// </summary>
internal static class SidebarGrabber
{
    private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(180);
    // The share of its length the grabber has while it is hidden.
    private const float HiddenLength = 0.4f;
    private static readonly UISettings System = new();

    /// <param name="edge">The sizer. Its thumb starts out hidden, through <c>IsThumbVisible="False"</c>.</param>
    /// <param name="sidebar">What to point at, next to the edge itself.</param>
    /// <param name="resized">Called when a drag ends, as the toolkit's sizers have no event for it.</param>
    internal static void ShowOnHover(SizerBase edge, UIElement sidebar, Action resized)
    {
        var overSidebar = false;
        var overEdge = false;
        var dragging = false;
        var isShown = false;
        void Update()
        {
            var show = overSidebar || overEdge || dragging || edge.FocusState == FocusState.Keyboard;
            if (show == isShown) return;
            isShown = show;
            if (edge.IsThumbVisible)
            {
                Animate(edge, show);
                return;
            }
            // From here on the thumb is always there, and only faded. It has to be drawn hidden once to fade in from that.
            Animate(edge, show: false, instantly: true);
            edge.IsThumbVisible = true;
            edge.DispatcherQueue.TryEnqueue(() => Animate(edge, isShown));
        }
        void Watch(UIElement element, RoutedEvent on, Action<bool> set, bool value) =>
            element.AddHandler(on, new PointerEventHandler((_, _) => { set(value); Update(); }), handledEventsToo: true);
        void EndDrag(bool isDown)
        {
            dragging = isDown;
            resized();
        }

        Watch(sidebar, UIElement.PointerEnteredEvent, over => overSidebar = over, true);
        Watch(sidebar, UIElement.PointerMovedEvent, over => overSidebar = over, true);
        Watch(sidebar, UIElement.PointerExitedEvent, over => overSidebar = over, false);
        Watch(edge, UIElement.PointerEnteredEvent, over => overEdge = over, true);
        Watch(edge, UIElement.PointerExitedEvent, over => overEdge = over, false);
        Watch(edge, UIElement.PointerPressedEvent, isDown => dragging = isDown, true);
        Watch(edge, UIElement.PointerReleasedEvent, EndDrag, false);
        Watch(edge, UIElement.PointerCaptureLostEvent, EndDrag, false);
        Watch(sidebar, UIElement.PointerCanceledEvent, over => overSidebar = over, false);
        // A sidebar that closes under the pointer does not say that the pointer left it.
        sidebar.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            if (sidebar.Visibility == Visibility.Visible) return;
            overSidebar = false;
            Update();
        });
        edge.GotFocus += (_, _) => Update();
        edge.LostFocus += (_, _) => Update();
    }

    // The template fades the thumb itself while it is pressed, so the layer around it is faded here. That layer keeps its
    // size, and with it the area that can be dragged.
    private static void Animate(SizerBase edge, bool show, bool instantly = false)
    {
        if (VisualTreeHelpers.FindDescendant<FrameworkElement>(edge, static part => part.Name == "RootGrid") is not { } layer ||
            VisualTreeHelpers.FindDescendant<FrameworkElement>(edge, static part => part.Name == "PART_Thumb") is not { } thumb)
            return;
        var animate = !instantly && System.AnimationsEnabled;
        layer.OpacityTransition = animate ? new ScalarTransition { Duration = Duration } : null;
        thumb.ScaleTransition = animate ? new Vector3Transition { Duration = Duration } : null;
        thumb.CenterPoint = new Vector3(thumb.ActualSize / 2, 0);
        layer.Opacity = show ? 1 : 0;
        thumb.Scale = show ? Vector3.One : new Vector3(1, HiddenLength, 1);
    }
}
