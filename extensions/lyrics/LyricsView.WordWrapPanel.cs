using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Rise.Lyrics;

internal sealed partial class LyricsView
{
    // Lays word blocks out in wrapping rows, aligned to the chosen lyric alignment.
    private sealed class WordWrapPanel : Panel
    {
        internal HorizontalAlignment Alignment { get; set; } = HorizontalAlignment.Left;

        protected override Size MeasureOverride(Size availableSize)
        {
            double x = 0, y = 0, rowHeight = 0, maxWidth = 0;
            var limit = double.IsInfinity(availableSize.Width) ? double.MaxValue : availableSize.Width;
            foreach (var child in Children)
            {
                child.Measure(new Size(limit, availableSize.Height));
                var sz = child.DesiredSize;
                if (x > 0 && x + sz.Width > limit)
                {
                    maxWidth = Math.Max(maxWidth, x);
                    x = 0;
                    y += rowHeight + 4;
                    rowHeight = 0;
                }
                x += sz.Width;
                rowHeight = Math.Max(rowHeight, sz.Height);
            }
            maxWidth = Math.Max(maxWidth, x);
            // Never report more width than the parent offered, otherwise the parent re-measures and the layout can cycle.
            var width = double.IsInfinity(availableSize.Width) ? maxWidth : Math.Min(maxWidth, availableSize.Width);
            return new Size(width, y + rowHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var rows = new List<(List<UIElement> Items, double Width, double Height)>();
            var current = new List<UIElement>();
            double rowWidth = 0, rowHeight = 0;

            foreach (var child in Children)
            {
                var sz = child.DesiredSize;
                if (current.Count > 0 && rowWidth + sz.Width > finalSize.Width)
                {
                    rows.Add((current, rowWidth, rowHeight));
                    current = new List<UIElement>();
                    rowWidth = 0;
                    rowHeight = 0;
                }
                current.Add(child);
                rowWidth += sz.Width;
                rowHeight = Math.Max(rowHeight, sz.Height);
            }
            if (current.Count > 0) rows.Add((current, rowWidth, rowHeight));

            double y = 0;
            foreach (var (items, width, height) in rows)
            {
                double x = Alignment switch
                {
                    HorizontalAlignment.Center => Math.Max(0, (finalSize.Width - width) / 2),
                    HorizontalAlignment.Right => Math.Max(0, finalSize.Width - width),
                    _ => 0,
                };
                foreach (var item in items)
                {
                    var sz = item.DesiredSize;
                    item.Arrange(new Rect(x, y, sz.Width, sz.Height));
                    x += sz.Width;
                }
                y += height + 4;
            }
            return finalSize;
        }
    }
}
