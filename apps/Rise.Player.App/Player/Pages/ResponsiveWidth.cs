using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Rise.App.Player;

/// <summary>Narrows a setting's fixed-width control on a page with less room, so no setting is clipped in the sidebar.</summary>
internal static class ResponsiveWidth
{
    private const double Smallest = 96;
    // What a settings card needs beside its control.
    private const double CardMargins = 96;

    internal static void SetMinimum(FrameworkElement control, double normal, double pageWidth)
    {
        if (Fit(normal, pageWidth) is { } width && Math.Abs(control.MinWidth - width) > 0.5) control.MinWidth = width;
    }

    internal static void Set(Slider slider, double normal, double pageWidth)
    {
        if (Fit(normal, pageWidth) is { } width && Math.Abs(slider.Width - width) > 0.5) slider.Width = width;
    }

    // Null while the page has not been laid out.
    private static double? Fit(double normal, double pageWidth) =>
        pageWidth <= 0 ? null : Math.Min(normal, Math.Max(Smallest, pageWidth - CardMargins));
}
