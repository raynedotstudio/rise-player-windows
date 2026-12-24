using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.App.Player.Tests;

// Discs are read and tested in native/rise-system and native/rise-core. This is how their answers arrive here.
[TestClass]
public sealed class AudioCdTests
{
    [TestMethod]
    public void Read_ReportsWhatIsNoDrive()
    {
        var error = Assert.ThrowsExactly<RiseCoreException>(() => CdContents.Read("Drive"));
        Assert.AreEqual("Drive is not a drive", error.Message);
    }

    [TestMethod]
    public void Contents_AreReadFromTheCore()
    {
        const string answer = """
            {"discId":"id-","text":{"title":"Album","artist":"","tracks":[{"trackNumber":1,"title":"First","artist":"Guest"}]},
             "tracks":[{"number":1,"duration":2000,"path":"cdda://?device=E:&track=1"}]}
            """;
        var disc = System.Text.Json.JsonSerializer.Deserialize(answer, CoreJson.Default.CdContents)!;

        Assert.AreEqual("id-", disc.DiscId);
        Assert.AreEqual("Album", disc.Text.Title);
        Assert.AreEqual(new CdTextTrack(1, "First", "Guest"), disc.Text.Tracks[0]);
        Assert.AreEqual(new CdTrack(1, System.TimeSpan.FromSeconds(2), "cdda://?device=E:&track=1"), disc.Tracks[0]);
    }

    [TestMethod]
    public void Drives_AreReadFromTheCore()
    {
        const string answer = """[{"name":"D:","disc":"audioCd"},{"name":"E:","disc":null}]""";
        var drives = System.Text.Json.JsonSerializer.Deserialize(answer, CoreJson.Default.OpticalDriveArray)!;

        CollectionAssert.AreEqual(new[] { new OpticalDrive("D:", DiscKind.AudioCd), new OpticalDrive("E:", null) }, drives);
        foreach (var drive in OpticalDrive.All()) Assert.AreEqual(drive.Name, DiscAddress.DriveName(drive.Name));
    }

    [TestMethod]
    public void Names_ComeFromTheDiscFirst()
    {
        var text = new CdText("Album", "", [new CdTextTrack(1, "First", "")]);
        var names = CdDiscNames.For([1], text, null, new CdDiscNames("Audio CD", "Unknown", [new CdLookupTrack("Track 1", "Unknown")]));

        Assert.AreEqual("Album", names.Title);
        Assert.AreEqual("Unknown", names.Artist);
        Assert.AreEqual("First", names.Tracks[0].Title);
    }
}
