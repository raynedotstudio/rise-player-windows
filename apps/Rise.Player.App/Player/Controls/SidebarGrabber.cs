using System;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace Rise.App.Player.Controls;

/// <summary>
/// Shows a sidebar's grabber only while the sidebar or its edge is pointed at, dragged, or reached by keyboard. The
/// edge can still be dragged when the grabber is hidden.
/// </summary>
internal static class SidebarGrabber
{
    /// <param name="resized">Called when a drag ends, as the toolkit's sizers have no event for it.</param>
    internal static void ShowOnHover(SizerBase edge, UIElement sidebar, Action resized)
    {
        var overSidebar = false;
        var overEdge = false;
        var dragging = false;
        void Update() => edge.IsThumbVisible = overSidebar || overEdge || dragging || edge.FocusState == FocusState.Keyboard;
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
        edge.GotFocus += (_, _) => Update();
        edge.LostFocus += (_, _) => Update();
    }
}
