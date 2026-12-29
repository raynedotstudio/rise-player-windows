using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Rise.Lyrics;

/// <summary>
/// The place of a row in the panel. A song has far more rows than fit on screen, and each is a button with layers of its
/// own for the compositor, so a row is only made while it is on screen or close to it. Until then its place is as high
/// as the row will be, so the others stay where they are.
/// </summary>
internal sealed class LyricSlot(LyricRow row, Func<LyricRowView> make)
{
    private readonly Border place = new();
    private double measured = double.NaN;
    private int? distance;
    private bool isBrowsing;

    internal LyricRow Row { get; } = row;

    internal FrameworkElement Element => place;

    /// <summary>How high the row is, or will be; not a number before that is known.</summary>
    internal double Height => View is not null && place.ActualHeight > 0 ? place.ActualHeight : measured;

    /// <summary>Null while the row is not made.</summary>
    internal LyricRowView? View { get; private set; }

    /// <summary>Makes the row, looking as it should at its distance from the current one.</summary>
    internal LyricRowView Fill()
    {
        if (View is { } made) return made;
        View = make();
        View.Place(distance, isBrowsing);
        place.Height = double.NaN;
        place.Child = View.Element;
        return View;
    }

    /// <summary>Lets go of the row and keeps its place.</summary>
    internal void Empty()
    {
        if (View is null) return;
        measured = Height;
        place.Height = measured;
        View.Discard();
        place.Child = null;
        View = null;
    }

    /// <summary>Sets how high the row would be at a width, while it is not made.</summary>
    internal void Measure(TextBlock ruler, LyricStyle style, double width)
    {
        if (View is not null || width <= LyricRowView.Padding.Left + LyricRowView.Padding.Right) return;
        double content;
        if (Row.Kind == LyricRowKind.Interlude) content = LyricInterludeView.HeightFor(style);
        else
        {
            ruler.Text = Row.Text;
            ruler.Measure(new Size(width - LyricRowView.Padding.Left - LyricRowView.Padding.Right, double.PositiveInfinity));
            content = ruler.DesiredSize.Height;
        }
        measured = content + LyricRowView.Padding.Top + LyricRowView.Padding.Bottom;
        place.Height = measured;
    }

    internal void Place(int? newDistance, bool browsing)
    {
        (distance, isBrowsing) = (newDistance, browsing);
        View?.Place(newDistance, browsing);
    }
}
