using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public class RemoteTrackInfoTests
{
    private static readonly RemoteTrackInfo Station = new("Chill Station", "Apple Music Radio", "", "station.jpg");

    [TestMethod]
    public void FilledFrom_KeepsTheSongAStationIsOn()
    {
        var song = new RemoteTrackInfo("Yellow", "Coldplay", "Parachutes", "yellow.jpg");

        Assert.AreEqual(song, song.FilledFrom(Station));
    }

    [TestMethod]
    public void FilledFrom_ShowsALiveBroadcastAsItsStation() =>
        Assert.AreEqual(Station, new RemoteTrackInfo("", " ", "", null).FilledFrom(Station));
}
