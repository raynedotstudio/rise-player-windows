using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player.Controls;

internal static class HubMargins
{
    /// <summary>
    /// Has a page scroll over the hub's margins too, so that its shelves are not cut off before the edge of the window.
    /// The margins are the panel's in the scroller and not the scroller's own padding, which would cut them off as well.
    /// </summary>
    internal static void Reach(FrameworkElement page, ScrollViewer scroller, Grid content)
    {
        DependencyObject? around = page;
        while (around is not null and not Grid { Name: "HubContentHost" }) around = VisualTreeHelper.GetParent(around);
        var side = around is Grid host ? host.Padding.Left : 0;
        if (content.Padding.Left == side) return;
        content.Padding = new Thickness(side, content.Padding.Top, side, content.Padding.Bottom);
        scroller.Margin = new Thickness(-side, 0, -side, 0);
    }
}
