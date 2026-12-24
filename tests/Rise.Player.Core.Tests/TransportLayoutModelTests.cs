using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;
using System.Linq;

namespace Rise.Tests;

[TestClass]
public sealed class TransportLayoutModelTests
{
    [TestMethod]
    public void DefaultPlacesPlaybackControlsLeftAndSidebarTogglesRight()
    {
        var model = TransportLayoutModel.Default();
        CollectionAssert.Contains(model.Items(TransportSection.Left).ToList(), TransportControl.Play);
        CollectionAssert.Contains(model.Items(TransportSection.Right).ToList(), TransportControl.Volume);
        Assert.AreEqual(0, model.Items(TransportSection.Center).Count);
    }

    [TestMethod]
    public void MoveTakesControlFromItsSectionIntoTheTargetAtIndex()
    {
        var model = TransportLayoutModel.Default();
        model.Move(TransportControl.Volume, TransportSection.Center, 0);
        CollectionAssert.AreEqual(new[] { TransportControl.Volume }, model.Items(TransportSection.Center).ToArray());
        CollectionAssert.DoesNotContain(model.Items(TransportSection.Right).ToList(), TransportControl.Volume);
    }

    [TestMethod]
    public void MoveWithinASectionReorders()
    {
        var model = TransportLayoutModel.Parse("Left:Play,Next,Previous|Center:|Right:");
        model.Move(TransportControl.Previous, TransportSection.Left, 0);
        // Controls the text left out follow in their default sections, so only the placed ones are compared.
        CollectionAssert.AreEqual(new[] { TransportControl.Previous, TransportControl.Play, TransportControl.Next },
            model.Items(TransportSection.Left).Take(3).ToArray());
    }

    [TestMethod]
    public void MoveClampsAnIndexPastTheEnd()
    {
        var model = TransportLayoutModel.Parse("Left:Play|Center:|Right:");
        model.Move(TransportControl.Play, TransportSection.Center, 99);
        CollectionAssert.AreEqual(new[] { TransportControl.Play }, model.Items(TransportSection.Center).ToArray());
    }

    [TestMethod]
    public void IndexAmongShownSkipsHiddenControlsAndTheOneMoving()
    {
        var model = TransportLayoutModel.Parse("Left:Time,Play,Next,Previous|Center:|Right:");
        Assert.AreEqual(1, model.IndexAmongShown(TransportControl.Volume, TransportSection.Left, 0, TransportControl.Time));
        Assert.AreEqual(2, model.IndexAmongShown(TransportControl.Volume, TransportSection.Left, 1, TransportControl.Time));
        // Play is the one moving, so the first place left is before Next.
        Assert.AreEqual(1, model.IndexAmongShown(TransportControl.Play, TransportSection.Left, 0, TransportControl.Time));
    }

    [TestMethod]
    public void IndexAmongShownPastTheEndIsTheEnd()
    {
        var model = TransportLayoutModel.Default();
        Assert.AreEqual(model.Items(TransportSection.Right).Count,
            model.IndexAmongShown(TransportControl.Play, TransportSection.Right, int.MaxValue, TransportControl.None));
        Assert.AreEqual(0, model.IndexAmongShown(TransportControl.Play, TransportSection.Center, 5, TransportControl.None));
    }

    [TestMethod]
    public void SerializeThenParseRoundTripsTheLayout()
    {
        var model = TransportLayoutModel.Default();
        model.Move(TransportControl.Time, TransportSection.Right, 0);
        var restored = TransportLayoutModel.Parse(model.Serialize());
        foreach (var section in new[] { TransportSection.Left, TransportSection.Center, TransportSection.Right })
            CollectionAssert.AreEqual(model.Items(section).ToArray(), restored.Items(section).ToArray());
    }

    [TestMethod]
    public void ParseDropsUnknownAndRepeatedNames()
    {
        var model = TransportLayoutModel.Parse("Left:Play,Bogus,Play|Center:Next|Right:Volume");
        Assert.AreEqual(TransportControl.Play, model.Items(TransportSection.Left)[0]);
        Assert.AreEqual(1, model.Items(TransportSection.Left).Count(c => c == TransportControl.Play));
        CollectionAssert.AreEqual(new[] { TransportControl.Next }, model.Items(TransportSection.Center).ToArray());
    }

    [TestMethod]
    public void ParseReturnsMissingControlsToTheirDefaultSections()
    {
        var model = TransportLayoutModel.Parse("Left:Play");
        CollectionAssert.Contains(model.Items(TransportSection.Left).ToList(), TransportControl.Next);
        CollectionAssert.Contains(model.Items(TransportSection.Right).ToList(), TransportControl.Volume);
        Assert.AreEqual(1, model.Items(TransportSection.Left).Count(c => c == TransportControl.Play));
    }

    [TestMethod]
    public void SpeedDefaultsToOverflowAndCanMoveToTheBar()
    {
        var model = TransportLayoutModel.Default();
        CollectionAssert.Contains(model.Items(TransportSection.Overflow).ToList(), TransportControl.Speed);
        model.Move(TransportControl.Speed, TransportSection.Left, 0);
        CollectionAssert.Contains(model.Items(TransportSection.Left).ToList(), TransportControl.Speed);
        CollectionAssert.DoesNotContain(model.Items(TransportSection.Overflow).ToList(), TransportControl.Speed);
    }

    [TestMethod]
    public void OverflowSectionRoundTripsThroughSerialize()
    {
        var model = TransportLayoutModel.Default();
        model.Move(TransportControl.Volume, TransportSection.Overflow, 0);
        var restored = TransportLayoutModel.Parse(model.Serialize());
        CollectionAssert.Contains(restored.Items(TransportSection.Overflow).ToList(), TransportControl.Volume);
    }

    [TestMethod]
    public void ParseOfNullOrDamagedTextGivesTheDefaultLayout()
    {
        var defaults = TransportLayoutModel.Default().Serialize();
        Assert.AreEqual(defaults, TransportLayoutModel.Parse(null).Serialize());
        Assert.AreEqual(defaults, TransportLayoutModel.Parse("not a layout").Serialize());
    }
}
