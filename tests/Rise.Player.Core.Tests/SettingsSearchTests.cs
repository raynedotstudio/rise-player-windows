using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public sealed class SettingsSearchTests
{
    private static readonly SettingsSearchEntry[] Entries =
    {
        new("App theme", "Choose how the app looks Light Dark Use system setting", "Personalise"),
        new("Window background", "Mica Acrylic Solid", "Personalise"),
        new("Subtitle font", "", "Personalise Subtitles"),
        new("Crossfade", "Blend the end of one song into the next", "Playback"),
        new("Volume boost", "Go above 100%", "Playback"),
        new("Audio device", "Where sound plays", "Playback"),
        new("Library locations", "Folders the app looks for music in", "Library"),
        new("Smart queue", "Keep the music going with similar songs", "Playback"),
        new("Streaming services", "Sign in to Apple Music or Spotify", "Playback"),
        new("Cache video thumbnails", "Save pictures of your videos", "Library"),
        new("Equaliser", "Shape the sound", "Playback"),
    };

    private static string? First(string query) =>
        SettingsSearch.Find(query, Entries) is [var first, ..] ? Entries[first].Title : null;

    [TestMethod]
    [DataRow("app theme", "App theme", DisplayName = "Exact")]
    [DataRow("them", "App theme", DisplayName = "Half typed")]
    [DataRow("theem", "App theme", DisplayName = "Swapped letters")]
    [DataRow("dark mode", "App theme", DisplayName = "Another word for it")]
    [DataRow("drak mode", "App theme", DisplayName = "Another word, misspelt")]
    [DataRow("how do i change the background", "Window background", DisplayName = "A question")]
    [DataRow("captions", "Subtitle font", DisplayName = "Synonym")]
    [DataRow("subtital", "Subtitle font", DisplayName = "Misspelt")]
    [DataRow("cross fade", "Crossfade", DisplayName = "Split in two")]
    [DataRow("volumeboost", "Volume boost", DisplayName = "Run together")]
    [DataRow("boost volume", "Volume boost", DisplayName = "Another order")]
    [DataRow("vlume", "Volume boost", DisplayName = "Missing letter")]
    [DataRow("louder", "Volume boost", DisplayName = "What it does")]
    [DataRow("speakers", "Audio device", DisplayName = "What it is for")]
    [DataRow("music folder", "Library locations", DisplayName = "In the description")]
    [DataRow("spotfy", "Streaming services", DisplayName = "Misspelt service")]
    [DataRow("log in", "Streaming services", DisplayName = "Split synonym")]
    [DataRow("thmbnails", "Cache video thumbnails", DisplayName = "Letters left out")]
    [DataRow("equalizer", "Equaliser", DisplayName = "American spelling")]
    [DataRow("mica", "Window background", DisplayName = "A choice it offers")]
    [DataRow("SMÁRT", "Smart queue", DisplayName = "Capitals and accents")]
    public void Find_PutsWhatWasMeantFirst(string query, string expected) => Assert.AreEqual(expected, First(query));

    [TestMethod]
    [DataRow("")]
    [DataRow("  ?! ")]
    [DataRow("xqzvw")]
    public void Find_NothingAlike_IsEmpty(string query) => Assert.AreEqual(0, SettingsSearch.Find(query, Entries).Count);

    [TestMethod]
    public void Find_StopsAtTheLimit() => Assert.IsTrue(SettingsSearch.Find("s", Entries, limit: 2).Count <= 2);

    [TestMethod]
    public void Find_EveryTitle_FindsItself()
    {
        foreach (var entry in Entries) Assert.AreEqual(entry.Title, First(entry.Title));
    }
}
