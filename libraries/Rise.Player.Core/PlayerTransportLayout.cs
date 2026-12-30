using System;
using System.Collections.Generic;

namespace Rise.App.Player;

[Flags]
public enum TransportControl
{
    None = 0, Play = 1, Previous = 2, Next = 4, Time = 8, Mute = 16,
    Volume = 32, Repeat = 64, Tracks = 128, Fit = 256, FullScreen = 512,
    SkipBack = 1024, SkipForward = 2048, Shuffle = 4096, Queue = 8192, Lyrics = 16384, Chapters = 32768, Settings = 65536,
    Speed = 131072, Share = 262144, Open = 1048576, OpenFileLocation = 2097152, Quality = 4194304,
    CompactOverlay = 8388608, Customise = 16777216
}

// Decides which now-playing bar controls are shown, from their measured widths. Previous and next are never dropped;
// the view disables them instead. Each side must fit half of the width left after the centre section, so the centre stays in the middle
// and a side never runs past its share and gets clipped.
public static class PlayerTransportLayout
{
    private const double ColumnGap = 16;
    private const double ItemSpacing = 4;
    private const double DefaultWidth = 44;

    private static readonly TransportControl[] OverflowOrder =
    {
        TransportControl.Queue, TransportControl.Lyrics, TransportControl.Tracks, TransportControl.Quality,
        TransportControl.Chapters, TransportControl.Fit, TransportControl.CompactOverlay, TransportControl.SkipBack, TransportControl.SkipForward,
        TransportControl.Volume, TransportControl.Time, TransportControl.FullScreen, TransportControl.Settings, TransportControl.Customise
    };

    // Always on the bar. Shuffle and repeat are added here only when they are not shown in the queue header.
    private static readonly TransportControl Always = TransportControl.Play | TransportControl.Previous | TransportControl.Next;

    private static readonly TransportControl ShuffleAndRepeat = TransportControl.Repeat | TransportControl.Shuffle;

    // widths: the measured outer width of each bar control. fixedRightWidth: controls that always sit at the right end.
    // pinned: controls that must stay on the bar (an open panel's toggle), so they can always be dismissed. They are never
    // dropped, even when the user keeps them in the overflow row; those sit at the right end while pinned.
    public static TransportControl Calculate(double availableWidth, IReadOnlyDictionary<TransportControl, double> widths,
        double fixedRightWidth, bool video, TransportLayoutModel layout, bool timeOnSeekBar, bool shuffleRepeatInQueue,
        TransportControl pinned = TransportControl.None)
    {
        var controls = Always | TransportControl.Volume | TransportControl.Queue | TransportControl.CompactOverlay | TransportControl.FullScreen | TransportControl.Settings | TransportControl.Customise;
        if (!shuffleRepeatInQueue) controls |= ShuffleAndRepeat;
        if (!timeOnSeekBar) controls |= TransportControl.Time;
        controls |= video
            ? TransportControl.Quality | TransportControl.Tracks | TransportControl.Chapters | TransportControl.SkipBack | TransportControl.SkipForward | TransportControl.Fit
            : TransportControl.Lyrics;
        controls |= BarControls(layout, shuffleRepeatInQueue);
        controls &= ~OverflowOnly(layout);
        // The seek bar already shows the time, whatever section the layout puts it in.
        if (timeOnSeekBar) controls &= ~TransportControl.Time;
        controls |= pinned;
        var rightWidth = fixedRightWidth + TotalWidth(PinnedOffBar(layout, pinned, shuffleRepeatInQueue), widths);
        while (!Fits(controls, availableWidth, widths, rightWidth, layout) && TryDropNext(ref controls, pinned)) { }
        return controls;
    }

    // Pinned controls that have no place in a bar section. The view puts them at the right end while they are pinned.
    public static TransportControl PinnedOffBar(TransportLayoutModel layout, TransportControl pinned, bool shuffleRepeatInQueue) =>
        pinned & ~BarControls(layout, shuffleRepeatInQueue);

    // A control is visible when the bar layout (or the queue header) selects it and the media state allows it.
    public static TransportControl VisibleControls(TransportControl bar, TransportControl available, TransportControl inQueueHeader) =>
        (bar | inQueueHeader) & available;

    // Controls the user placed in a bar section. They are candidates for the bar, subject to the width fit.
    public static TransportControl BarControls(TransportLayoutModel layout, bool shuffleRepeatInQueue)
    {
        var result = TransportControl.None;
        foreach (var section in new[] { TransportSection.Left, TransportSection.Center, TransportSection.Right })
            foreach (var control in layout.Items(section)) result |= control;
        if (!shuffleRepeatInQueue) return result;
        return result & ~ShuffleAndRepeat;
    }

    // Controls the user placed in the overflow row. They never appear on the bar, only in the ... menu.
    public static TransportControl OverflowOnly(TransportLayoutModel layout)
    {
        var result = TransportControl.None;
        foreach (var control in layout.Items(TransportSection.Overflow)) result |= control;
        return result;
    }

    private static bool Fits(TransportControl controls, double availableWidth, IReadOnlyDictionary<TransportControl, double> widths,
        double fixedRightWidth, TransportLayoutModel layout)
    {
        var left = SectionWidth(controls, widths, layout, TransportSection.Left);
        var centre = SectionWidth(controls, widths, layout, TransportSection.Center);
        var right = SectionWidth(controls, widths, layout, TransportSection.Right) + fixedRightWidth;
        return 2 * Math.Max(left, right) + centre + 2 * ColumnGap <= availableWidth;
    }

    private static double SectionWidth(TransportControl controls, IReadOnlyDictionary<TransportControl, double> widths,
        TransportLayoutModel layout, TransportSection section)
    {
        double total = 0;
        foreach (var control in layout.Items(section))
            if ((controls & control) != 0) total += WidthOf(control, widths) + ItemSpacing;
        return total;
    }

    private static bool TryDropNext(ref TransportControl controls, TransportControl pinned)
    {
        foreach (var control in OverflowOrder)
        {
            if ((controls & control) == 0 || (pinned & control) != 0) continue;
            controls &= ~control;
            return true;
        }
        return false;
    }

    private static double WidthOf(TransportControl control, IReadOnlyDictionary<TransportControl, double> widths) =>
        widths.TryGetValue(control, out var width) ? width : DefaultWidth;

    // Total width of a set of controls, each followed by the item spacing.
    private static double TotalWidth(TransportControl controls, IReadOnlyDictionary<TransportControl, double> widths)
    {
        double total = 0;
        foreach (var control in Enum.GetValues<TransportControl>())
            if (control != TransportControl.None && (controls & control) == control)
                total += WidthOf(control, widths) + ItemSpacing;
        return total;
    }
}
