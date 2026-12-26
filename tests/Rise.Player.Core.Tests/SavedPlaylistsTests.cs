using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player.Tests;

/// <summary>The playlists as the app calls them. Their rules are tested in the shared core.</summary>
[TestClass]
public sealed class SavedPlaylistsTests
{
    private readonly string root = Directory.CreateTempSubdirectory("rise-playlists").FullName;
    private RiseSettings settings = null!;
    private SavedPlaylists playlists = null!;
    private int changes;

    [TestInitialize]
    public void Open()
    {
        settings = RiseSettings.Open(Path.Combine(root, "settings.json"), out _);
        playlists = new SavedPlaylists(settings, Path.Combine(root, "Playlists"));
        playlists.Changed += () => changes++;
    }

    private static PlaylistSong[] Songs(params string[] paths) => System.Array.ConvertAll(paths, path => new PlaylistSong(path));

    [TestCleanup]
    public void Close()
    {
        settings.Dispose();
        Directory.Delete(root, recursive: true);
    }

    [TestMethod]
    public void APlaylist_IsMadeEditedAndRemoved()
    {
        string[] songs = [Song("a.mp3"), Song("björk.mp3")];
        var (playlist, problem) = playlists.Create(new NewPlaylist("東京 🎵 \"x\"", "Mine"), Songs(songs));
        Assert.IsNull(problem);
        Assert.AreEqual(playlist, playlists.All().Single());
        CollectionAssert.AreEqual(songs, playlists.Entries(playlist));

        playlists.Append(playlist, Songs(songs[0], Song("c.mp3")));
        playlists.MoveEntry(playlist, 2, -1);
        playlists.RemoveEntry(playlist, 0);
        CollectionAssert.AreEqual(new[] { Song("c.mp3"), songs[1] }, playlists.Entries(playlist));

        Assert.AreEqual(1, changes, "Only the list's own changes are announced.");
        playlists.Rename(playlist, "Other");
        Assert.AreEqual("New", playlists.SetDescription(playlists.All().Single(), " New ").Description);
        Assert.AreEqual("Other", playlists.All().Single().Name);
        playlists.Remove(playlist);
        Assert.AreEqual(4, changes);
        Assert.AreEqual(0, playlists.All().Length);
        Assert.IsTrue(File.Exists(playlist.FilePath));
    }

    [TestMethod]
    public void TheFavourites_AreMadeOnceAndKnowStreamedSongs()
    {
        var made = playlists.Favourites("Favourites");
        Assert.AreEqual(made, playlists.Favourites("Other"));
        Assert.AreEqual(1, changes);
        Assert.IsTrue(playlists.IsFavourites(made));
        Assert.ThrowsExactly<RiseCoreException>(() => playlists.Remove(made));

        var streamed = new PlaylistSong("applemusic://song/1", "One", "Band", "Album", "https://a.example/1.jpg", 1000);
        Assert.AreEqual(2, playlists.AddFavourites([streamed, new PlaylistSong(Song("a.mp3"))]));
        Assert.AreEqual(0, playlists.AddFavourites([streamed]));
        Assert.AreEqual(streamed, playlists.SongDetails().Single());
        CollectionAssert.AreEqual(new[] { streamed.Path, Song("a.mp3") }, playlists.FavouritePaths());
        playlists.RemoveFavourites([streamed.Path]);
        CollectionAssert.AreEqual(new[] { Song("a.mp3") }, playlists.Entries(made));

        var mine = playlists.Create(new NewPlaylist("Mine"), []).Playlist;
        playlists.Append(mine, [streamed]);
        Assert.AreEqual(streamed, playlists.SongDetails().Single());
    }

    [TestMethod]
    [DataRow("Björk – \"Jóga\" \\ <b>&amp;</b>")]
    [DataRow("東京 🎵 İstanbul")]
    [DataRow("line\nbreak\ttab")]
    public void Text_CrossesUnchanged(string text)
    {
        playlists.Create(new NewPlaylist(text), []);
        Assert.AreEqual(text, playlists.All().Single().Name);
    }

    [TestMethod]
    public void ACover_IsCopiedAndTakenAway()
    {
        var picture = Song("cover.png");
        var playlist = playlists.Create(new NewPlaylist("With", null, picture), []).Playlist;
        Assert.AreNotEqual(picture, playlist.CoverPath);
        Assert.IsTrue(File.Exists(playlist.CoverPath));
        Assert.IsNull(playlists.SetCover(playlist, null).CoverPath);
        Assert.IsFalse(File.Exists(playlist.CoverPath));
    }

    [TestMethod]
    public void AFile_IsImportedUnlessItHasNoTracks()
    {
        var path = Path.Combine(root, "Imported.m3u8");
        playlists.Write(path, [Song("a.mp3")]);
        Assert.AreEqual("Imported", playlists.Import(path)?.Name);
        var empty = Path.Combine(root, "empty.m3u8");
        File.WriteAllText(empty, "#EXTM3U\n");
        Assert.IsNull(playlists.Import(empty));
        Assert.AreEqual(1, changes);
        Assert.ThrowsExactly<RiseCoreException>(() => playlists.Import(Path.Combine(root, "gone.m3u8")));

        var copy = Path.Combine(root, "copy.xspf");
        playlists.Export(playlists.All().Single(), copy);
        CollectionAssert.AreEqual(new[] { Song("a.mp3") }, playlists.Entries(new SavedPlaylist("", copy)));
    }

    [TestMethod]
    public void Summaries_CountTracksAndSayWhatCouldNotBeRead()
    {
        var kept = playlists.Create(new NewPlaylist("Kept"), Songs(Song("a.mp3"), Song("b.mp3"))).Playlist;
        var lost = playlists.Create(new NewPlaylist("Lost"), Songs(Song("a.mp3"))).Playlist;
        File.Delete(lost.FilePath);
        using var indexer = new LibraryIndexer(Path.Combine(root, "library.db"), [".mp3"]);

        foreach (var summaries in new[] { playlists.Summaries(null), playlists.Summaries(indexer.Index) })
        {
            Assert.AreEqual(new PlaylistSummary(kept, 2, 0, null), summaries[0]);
            Assert.AreEqual(0, summaries[1].TrackCount);
            Assert.IsNotNull(summaries[1].Problem);
        }
    }

    private string Song(string name)
    {
        var path = Path.Combine(root, name);
        if (!File.Exists(path)) File.WriteAllBytes(path, [1]);
        return path;
    }
}
