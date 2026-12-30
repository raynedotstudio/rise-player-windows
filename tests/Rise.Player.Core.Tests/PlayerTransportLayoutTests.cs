using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

[TestClass]
public sealed class PlayerTransportLayoutTests
{
    private static readonly IReadOnlyDictionary<TransportControl, double> Widths = new Dictionary<TransportControl, double>
    {
        [TransportControl.Play] = 60,
        [TransportControl.Previous] = 52,
        [TransportControl.Next] = 52,
        [TransportControl.Time] = 72,
    };

    private static TransportControl Calculate(double width, bool video = true, bool timeOnSeekBar = false, bool shuffleRepeatInQueue = true) =>
        PlayerTransportLayout.Calculate(width, Widths, 44, video, TransportLayoutModel.Default(), timeOnSeekBar, shuffleRepeatInQueue);

    [TestMethod]
    public void PreviousAndNextAreKeptAtAnyWidth()
    {
        var controls = Calculate(0);
        Assert.IsTrue(controls.HasFlag(TransportControl.Previous));
        Assert.IsTrue(controls.HasFlag(TransportControl.Next));
    }

    [TestMethod]
    public void VisibleControls_ShowsBarControlsThatAreAllowed()
    {
        var visible = PlayerTransportLayout.VisibleControls(
            bar: TransportControl.Volume | TransportControl.Queue,
            available: TransportControl.Volume,
            inQueueHeader: TransportControl.None);

        Assert.AreEqual(TransportControl.Volume, visible);
    }

    [TestMethod]
    public void VisibleControls_ShowsQueueHeaderControlsEvenWhenNotOnTheBar()
    {
        var visible = PlayerTransportLayout.VisibleControls(
            bar: TransportControl.None,
            available: TransportControl.Shuffle | TransportControl.Repeat,
            inQueueHeader: TransportControl.Shuffle | TransportControl.Repeat);

        Assert.AreEqual(TransportControl.Shuffle | TransportControl.Repeat, visible);
    }

    [TestMethod]
    public void VisibleControls_HidesUnavailableControlsEvenWhenOnTheBar()
    {
        var visible = PlayerTransportLayout.VisibleControls(
            bar: TransportControl.Share | TransportControl.Speed,
            available: TransportControl.Speed,
            inQueueHeader: TransportControl.None);

        Assert.AreEqual(TransportControl.Speed, visible);
    }

    [TestMethod]
    public void EverythingFitsInAWideBar()
    {
        var controls = Calculate(2000);
        Assert.IsTrue(controls.HasFlag(TransportControl.Volume));
        Assert.IsTrue(controls.HasFlag(TransportControl.Customise));
        Assert.IsFalse(controls.HasFlag(TransportControl.Settings));
        Assert.IsTrue(controls.HasFlag(TransportControl.Tracks));
    }

    [TestMethod]
    public void NarrowBarDropsLowerPriorityControlsFirst()
    {
        var controls = Calculate(560);
        Assert.IsFalse(controls.HasFlag(TransportControl.Queue));
        Assert.IsTrue(controls.HasFlag(TransportControl.Play));
    }

    [TestMethod]
    public void OverflowSectionControlsNeverShowOnTheBar()
    {
        var layout = TransportLayoutModel.Default();
        layout = layout.Place(TransportControl.Volume, TransportSection.Overflow, 0);
        var controls = PlayerTransportLayout.Calculate(2000, Widths, 44, true, layout, false, true);
        Assert.IsFalse(controls.HasFlag(TransportControl.Volume));
        Assert.IsTrue(PlayerTransportLayout.OverflowOnly(layout).HasFlag(TransportControl.Volume));
    }

    [TestMethod]
    public void TimeLeavesTheBarWhenItIsOnTheSeekBar()
    {
        Assert.IsFalse(Calculate(2000, timeOnSeekBar: true).HasFlag(TransportControl.Time));
        Assert.IsTrue(Calculate(2000, timeOnSeekBar: false).HasFlag(TransportControl.Time));
    }

    [TestMethod]
    public void ShuffleAndRepeatStayOffTheBarWhenShownInQueue()
    {
        var controls = Calculate(2000, shuffleRepeatInQueue: true);
        Assert.IsFalse(controls.HasFlag(TransportControl.Shuffle));
        Assert.IsFalse(controls.HasFlag(TransportControl.Repeat));
    }

    [TestMethod]
    public void ShuffleAndRepeatMoveToTheBarWhenNotShownInQueue()
    {
        var controls = Calculate(2000, shuffleRepeatInQueue: false);
        Assert.IsTrue(controls.HasFlag(TransportControl.Shuffle));
        Assert.IsTrue(controls.HasFlag(TransportControl.Repeat));
    }
    [TestMethod]
    public void PinnedControlIsNeverDroppedWhenNarrow()
    {
        var layout = TransportLayoutModel.Default();
        var controls = PlayerTransportLayout.Calculate(0, Widths, 44, false, layout, false, true,
            TransportControl.Lyrics | TransportControl.Queue);
        Assert.IsTrue(controls.HasFlag(TransportControl.Lyrics));
        Assert.IsTrue(controls.HasFlag(TransportControl.Queue));
        Assert.IsFalse(controls.HasFlag(TransportControl.Volume));
    }

    [TestMethod]
    public void PinnedControlInOverflowRowStaysOnTheBar()
    {
        var layout = TransportLayoutModel.Default();
        layout = layout.Place(TransportControl.Lyrics, TransportSection.Overflow, 0);
        var controls = PlayerTransportLayout.Calculate(2000, Widths, 44, false, layout, false, true, TransportControl.Lyrics);
        Assert.IsTrue(controls.HasFlag(TransportControl.Lyrics));
        Assert.AreEqual(TransportControl.Lyrics, PlayerTransportLayout.PinnedOffBar(layout, TransportControl.Lyrics, true));
    }

    [TestMethod]
    public void PinnedOffBarControlTakesRoomFromOthers()
    {
        var layout = TransportLayoutModel.Default();
        layout = layout.Place(TransportControl.Lyrics, TransportSection.Overflow, 0);
        var width = 400.0;
        while (!PlayerTransportLayout.Calculate(width, Widths, 44, false, layout, false, true).HasFlag(TransportControl.Customise)) width += 4;
        var pinned = PlayerTransportLayout.Calculate(width, Widths, 44, false, layout, false, true, TransportControl.Lyrics);
        var unpinned = PlayerTransportLayout.Calculate(width, Widths, 44, false, layout, false, true);
        Assert.IsTrue(pinned.HasFlag(TransportControl.Lyrics));
        // Something else left the bar to make room, so nothing is clipped.
        Assert.AreNotEqual(unpinned, pinned & ~TransportControl.Lyrics);
    }
}
