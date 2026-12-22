using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Rise.Lyrics;

/// <summary>
/// Lays the blocks of a line out in wrapping rows. Each block is a word or a syllable, and the syllables of one word
/// are never parted.
/// </summary>
internal sealed partial class WordWrapPanel : Panel
{
    private const double RowGap = 4;

    private readonly HashSet<UIElement> wordEnds = new(ReferenceEqualityComparer.Instance);

    internal HorizontalAlignment Alignment { get; init; } = HorizontalAlignment.Left;

    internal void Add(UIElement block, bool endsWord)
    {
        Children.Add(block);
        if (endsWord) wordEnds.Add(block);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = 0, height = 0;
        foreach (var row in Rows(availableSize.Width))
        {
            width = Math.Max(width, row.Width);
            height += row.Height + (height > 0 ? RowGap : 0);
        }
        // Never more than was offered, or the parent measures again and the layout can cycle.
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (var row in Rows(finalSize.Width))
        {
            var spare = Math.Max(0, finalSize.Width - row.Width);
            var x = Alignment switch
            {
                HorizontalAlignment.Center => spare / 2,
                HorizontalAlignment.Right => spare,
                _ => 0,
            };
            for (var i = row.First; i < row.End; i++)
            {
                var size = Children[i].DesiredSize;
                Children[i].Arrange(new Rect(x, y, size.Width, size.Height));
                x += size.Width;
            }
            y += row.Height + RowGap;
        }
        return finalSize;
    }

    private readonly record struct Row(int First, int End, double Width, double Height);

    private IEnumerable<Row> Rows(double limit)
    {
        var row = default(Row);
        for (var i = 0; i < Children.Count;)
        {
            var end = i;
            double width = 0, height = 0;
            do
            {
                var size = Children[end].DesiredSize;
                width += size.Width;
                height = Math.Max(height, size.Height);
            }
            while (!wordEnds.Contains(Children[end++]) && end < Children.Count);

            // Half a pixel of tolerance, as arranging can be given a rounded width.
            if (row.End > row.First && row.Width + width > limit + 0.5)
            {
                yield return row;
                row = new Row(i, end, width, height);
            }
            else
            {
                row = new Row(row.First, end, row.Width + width, Math.Max(row.Height, height));
            }
            i = end;
        }
        if (row.End > row.First) yield return row;
    }
}
