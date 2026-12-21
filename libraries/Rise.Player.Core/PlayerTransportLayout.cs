using System;
using System.Collections.Generic;
using Rise.Library.Native;

namespace Rise.App.Player;

[Flags]
public enum TransportControl
{
    None = 0, Play = 1, Previous = 2, Next = 4, Time = 8, Mute = 16,
    Volume = 32, Repeat = 64, Tracks = 128, Fit = 256, FullScreen = 512,
    SkipBack = 1024, SkipForward = 2048, Shuffle = 4096, Queue = 8192, Lyrics = 16384, Chapters = 32768, Settings = 65536,
    Speed = 131072, Share = 262144, Cast = 524288, Open = 1048576, OpenFileLocation = 2097152
}

// Decides which now-playing bar controls are shown, from their measured widths.
// Delegates layout calculation to the native Rust core (`rise_core`).
public static class PlayerTransportLayout
{
    private static readonly TransportControl ShuffleAndRepeat = TransportControl.Repeat | TransportControl.Shuffle;

    public static TransportControl Calculate(double availableWidth, IReadOnlyDictionary<TransportControl, double> widths,
        double fixedRightWidth, bool video, TransportLayoutModel layout, bool timeOnSeekBar, bool shuffleRepeatInQueue)
    {
        var ids = new uint[widths.Count];
        var vals = new double[widths.Count];
        var i = 0;
        foreach (var pair in widths)
        {
            ids[i] = (uint)pair.Key;
            vals[i] = pair.Value;
            i++;
        }
        return (TransportControl)RiseCoreNative.CalculateTransportControls(
            availableWidth,
            ids,
            vals,
            fixedRightWidth,
            video,
            layout.Serialize(),
            timeOnSeekBar,
            shuffleRepeatInQueue);
    }

    public static TransportControl VisibleControls(TransportControl bar, TransportControl available, TransportControl inQueueHeader) =>
        (TransportControl)RiseCoreNative.TransportVisibleControls((uint)bar, (uint)available, (uint)inQueueHeader);

    public static TransportControl BarControls(TransportLayoutModel layout, bool shuffleRepeatInQueue)
    {
        var result = TransportControl.None;
        foreach (var section in new[] { TransportSection.Left, TransportSection.Center, TransportSection.Right })
            foreach (var control in layout.Items(section)) result |= control;
        return shuffleRepeatInQueue ? result & ~ShuffleAndRepeat : result;
    }

    public static TransportControl OverflowOnly(TransportLayoutModel layout)
    {
        var result = TransportControl.None;
        foreach (var control in layout.Items(TransportSection.Overflow)) result |= control;
        return result;
    }
}
