using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library.Native;

namespace Rise.Library.Tests;

[TestClass]
public sealed class RiseSettingsTests
{
    private string _root = "";

    [TestInitialize]
    public void Setup() => _root = Path.Combine(Path.GetTempPath(), "rise-settings-tests-" + Guid.NewGuid().ToString("N"));

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string FilePath => Path.Combine(_root, "settings.json");

    [TestMethod]
    public void Shortcuts_MoveFromOneActionToAnother()
    {
        using var settings = RiseSettings.Open(FilePath, out _);
        Shortcut Find(string id) => Array.Find(settings.Shortcuts(), shortcut => shortcut.Id == id)!;
        Assert.AreEqual(new KeyUse(true, "mute"), settings.ShortcutUse("M"));
        Assert.IsFalse(settings.ShortcutUse("Escape").IsUsable);

        settings.GiveShortcut("next", "M", insteadOf: null);
        CollectionAssert.AreEqual(new[] { "Shift+N", "M" }, Find("next").Keys);
        Assert.IsTrue(Find("mute") is { Keys.Length: 0, IsChanged: true, Group: "sound" });
        settings.TakeShortcut("next", "Shift+N");
        settings.ResetShortcut("mute");
        Assert.AreEqual(0, Find("next").Keys.Length);
        CollectionAssert.AreEqual(new[] { "M" }, Find("mute").Keys);
        Assert.ThrowsExactly<RiseCoreException>(() => settings.GiveShortcut("next", "Escape", insteadOf: null));
    }

    [TestMethod]
    public void ReadsDefaultsAndPersistsClampedValues()
    {
        using (var settings = RiseSettings.Open(FilePath, out var opened))
        {
            Assert.AreEqual(SettingsOpened.New, opened);
            Assert.AreEqual(100, settings.GetInt("Player.Volume"));
            Assert.AreEqual("Mica", settings.GetString("Hub.Material"));
            settings.Set("Player.Volume", 250);
            settings.Set("Player.Volume.BoostPercent", 60);
            settings.Set("Component.Lyrics.Enabled", false);
            var refused = Assert.ThrowsException<RiseCoreException>(() => settings.Set("Player.Volume", "loud"));
            Assert.AreEqual(RiseStatus.InvalidArgument, refused.Status);
        }

        using var reopened = RiseSettings.Open(FilePath, out var again);
        Assert.AreEqual(SettingsOpened.Existing, again);
        Assert.AreEqual(100, reopened.GetInt("Player.Volume"));
        Assert.AreEqual(50, reopened.GetInt("Player.Volume.BoostPercent"));
        Assert.AreEqual(false, reopened.GetBool("Component.Lyrics.Enabled"));
    }

    [TestMethod]
    public void ImportsLegacyValuesOnceAndKeepsListsAndResumePositions()
    {
        using var settings = RiseSettings.Open(FilePath, out _);
        var imported = settings.Import(new Dictionary<string, object?>
        {
            ["Player.Volume"] = 40,
            ["Player.Library.MusicFolders"] = "C:\\Music\nD:\\Songs",
            ["Player.Resume.Positions"] = "C:\\film.mkv\t120000",
            ["Window.Width"] = 1280,
            ["Ignored.Object"] = new object(),
        });
        Assert.AreEqual(4, imported);
        Assert.AreEqual(40, settings.GetInt("Player.Volume"));
        CollectionAssert.AreEqual(new[] { "C:\\Music", "D:\\Songs" }, settings.GetList("Player.Library.Folders"));
        Assert.AreEqual(new ResumeStart(ResumeStartKind.Offer, 120_000), settings.ResumeStart("c:\\FILM.mkv"));

        settings.ListAdd("Library.HiddenPaths", ["C:\\a.mp3", "c:\\A.MP3"]);
        CollectionAssert.AreEqual(new[] { "C:\\a.mp3" }, settings.GetList("Library.HiddenPaths"));
        Assert.IsTrue(settings.ResumeUpdate("C:\\film.mkv", 10_000_000, 10_010_000));
        Assert.AreEqual(ResumeStartKind.FromStart, settings.ResumeStart("C:\\film.mkv").Kind);
    }

    [TestMethod]
    public void RecentlyPlayed_IsKeptNewestFirst()
    {
        using var settings = RiseSettings.Open(FilePath, out _);
        var film = new RecentItem("C:\\film.mkv", "Film – ü", "", "", IsVideo: true);
        settings.RecentRecord(film);
        var streamed = new RecentItem("applemusic://song/1", "Streamed", "Band", "Album", IsVideo: false, "https://a.example/1.jpg");
        settings.RecentRecord(streamed);
        settings.RecentRecord(new RecentItem("cdda://1", "Track 1", "", "", IsVideo: false));
        settings.RecentRecord(new RecentItem("C:\\song.mp3", "", "Band", "Album", IsVideo: false));
        CollectionAssert.AreEqual(new[] { new RecentItem("C:\\song.mp3", "song", "Band", "Album", IsVideo: false), streamed, film }, settings.Recent());
        settings.RecentClear("c:\\SONG.mp3");
        CollectionAssert.AreEqual(new[] { streamed, film }, settings.Recent());
        settings.RecentClear();
        Assert.AreEqual(0, settings.Recent().Length);
    }

    [TestMethod]
    public void RecentlyPlayed_ShowsASongFromSeveralPlacesOnce()
    {
        using var settings = RiseSettings.Open(FilePath, out _);
        settings.RecentRecord(new RecentItem("applemusic://song/1", "Song", "Band", "Album", IsVideo: false));
        settings.RecentRecord(new RecentItem("C:\\song.mp3", "Song", "Band", "Album", IsVideo: false));
        Assert.AreEqual(1, settings.Recent().Length);
        var shown = settings.Recent()[0];
        Assert.AreEqual("C:\\song.mp3", shown.Path);
        CollectionAssert.AreEqual(new[] { "applemusic://song/1" }, shown.Elsewhere);
        settings.RecentClear("C:\\song.mp3");
        Assert.AreEqual(0, settings.Recent().Length);
    }

    [TestMethod]
    public void RecentSearches_AreKeptNewestFirstAndOnce()
    {
        using var settings = RiseSettings.Open(FilePath, out _);
        settings.RecordSearch("jazz");
        settings.RecordSearch(" Björk ");
        settings.RecordSearch("JAZZ");
        settings.RecordSearch("a");
        CollectionAssert.AreEqual(new[] { "JAZZ", "Björk" }, settings.RecentSearches());
        settings.ForgetSearch("JAZZ");
        CollectionAssert.AreEqual(new[] { "Björk" }, settings.RecentSearches());
        settings.ForgetSearch(null);
        Assert.AreEqual(0, settings.RecentSearches().Length);
    }
}
