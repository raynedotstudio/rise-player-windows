using System.Linq;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.App.Player;

namespace Rise.Player.Core.Tests;

// The rules are tested in rise-player-core; these see that what crosses is read on both sides.
[TestClass]
public sealed class SmallRulesTests
{
    [TestMethod]
    public void TheHubStartsWithThePageOfTheSettings()
    {
        Assert.AreEqual("albums", HubStart.Page("last", "albums"));
        Assert.IsNull(HubStart.Page("home", "albums"));
        Assert.IsTrue(HubStart.IsPage("songs"));
    }

    [TestMethod]
    public void EveryNoticeIsRead()
    {
        var kinds = WindowRules.Notices(new(HasError: false, HasStatus: true, NeedsRestart: true, CanResume: true, IsReading: true, Seconds: 5))
            .Concat(WindowRules.Notices(new(true, false, false, false, false, 5))).Select(notice => notice.Kind).ToArray();
        CollectionAssert.AreEquivalent(System.Enum.GetValues<NoticeKind>(), kinds);
    }

    [TestMethod]
    public void TheDevicesOfAnExtensionAreRead()
    {
        using var list = JsonDocument.Parse("""[{"id":"1","name":"Phone","glyph":"p","iconPath":"a.png"},{"id":"2"}]""");
        Assert.AreEqual(new SidebarDevice("1", "Phone", "p", "a.png"), SidebarDevice.Read(list.RootElement).Single());
    }

    [TestMethod]
    public void TheSongThatPlaysIsFound()
    {
        var row = new SongRow(["C:/a.mp3"], ["C:/b.mp3"], "Song", "Band");
        Assert.IsTrue(row.IsPlaying(new SongPlaying("c:/B.mp3", "", "")));
        Assert.IsFalse(row.IsPlaying(new SongPlaying("C:/c.mp3", "Song", "Band")));
    }

    [TestMethod]
    public void EachSongHasItsPage()
    {
        MusicTrack Song(string? id) => new("Song", "Band", "", null, null, default) { AppleMusicId = id };
        CollectionAssert.AreEqual(new[] { "https://music.apple.com/gb/song/1440", null },
            SongPages.Of([Song("1440"), Song(null)], "https://music.apple.com/gb/album/x/1"));
    }

    [TestMethod]
    public async System.Threading.Tasks.Task ShufflingAndDroppingKeepEverySong()
    {
        var songs = Enumerable.Range(0, 50).ToArray();
        CollectionAssert.AreEquivalent(songs, QueueEdits.Shuffled(songs));
        CollectionAssert.AreEqual(new[] { "no such.mp3" }, await DroppedFiles.ToPlayAsync(["no such.mp3", "no such.txt"]));
        Assert.AreEqual(0, (await DroppedFiles.FilmsInAsync(["no such folder"])).Length);
    }
}
