using System;
using Microsoft.UI.Xaml.Controls;

namespace Rise.DeviceSupport;

// Lays children out left to right at their own width, starting a new row when one does not fit.
internal sealed partial class FlowWrapPanel(double horizontalSpacing, double verticalSpacing) : Panel
{
    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size availableSize)
    {
        var maxWidth = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
        double x = 0, y = 0, rowHeight = 0, totalWidth = 0;

        foreach (var child in Children)
        {
            child.Measure(new Windows.Foundation.Size(availableSize.Width, availableSize.Height));
            var desired = child.DesiredSize;
            if (x > 0 && x + desired.Width > maxWidth)
            {
                totalWidth = Math.Max(totalWidth, x - horizontalSpacing);
                x = 0;
                y += rowHeight + verticalSpacing;
                rowHeight = 0;
            }

            x += desired.Width + horizontalSpacing;
            rowHeight = Math.Max(rowHeight, desired.Height);
        }

        if (x > 0)
            totalWidth = Math.Max(totalWidth, x - horizontalSpacing);

        return new Windows.Foundation.Size(Math.Min(totalWidth, maxWidth), y + rowHeight);
    }

    protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size finalSize)
    {
        double x = 0, y = 0, rowHeight = 0;
        foreach (var child in Children)
        {
            var desired = child.DesiredSize;
            if (x > 0 && x + desired.Width > finalSize.Width)
            {
                x = 0;
                y += rowHeight + verticalSpacing;
                rowHeight = 0;
            }

            child.Arrange(new Windows.Foundation.Rect(x, y, desired.Width, desired.Height));
            x += desired.Width + horizontalSpacing;
            rowHeight = Math.Max(rowHeight, desired.Height);
        }

        return new Windows.Foundation.Size(finalSize.Width, y + rowHeight);
    }
}
