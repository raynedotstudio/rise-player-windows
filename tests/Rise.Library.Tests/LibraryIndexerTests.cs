using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.Library.Tests;

[TestClass]
public sealed class LibraryIndexerTests
{
    private string _root = "";
    private readonly List<LibraryIndexer> _indexers = [];

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "rise-library-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "media", "nested"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        // Indexers hold the database open until disposed.
        foreach (var indexer in _indexers) indexer.Dispose();
        _indexers.Clear();
        // A scan that a change set off lets go of the database just after it has said it is finished.
        for (var tries = 0; Directory.Exists(_root); tries++)
        {
            try { Directory.Delete(_root, recursive: true); }
            catch (IOException) when (tries < 40) { System.Threading.Thread.Sleep(50); }
        }
    }

    [TestMethod]
    public async Task RefreshAsync_FindsSupportedFilesRecursively()
    {
        var mediaFolder = Path.Combine(_root, "media");
        WriteMp3(Path.Combine(mediaFolder, "song.mp3"));
        WriteMp3(Path.Combine(mediaFolder, "nested", "clip.MP3"));
        File.WriteAllText(Path.Combine(mediaFolder, "notes.txt"), "");

        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);

        CollectionAssert.AreEquivalent(
            new[] { "clip.MP3", "song.mp3" },
            indexer.Items.Select(item => item.Name).ToArray());
        Assert.IsNotNull(indexer.LastIndexed);
        Assert.IsTrue(indexer.Items.All(item => item.Created > DateTimeOffset.MinValue));
    }

    [TestMethod]
    public async Task OpenCatalog_BuildsSectionsAndSearchesWithoutHiddenFiles()
    {
        var mediaFolder = Path.Combine(_root, "media");
        WriteMp3(Path.Combine(mediaFolder, "song.mp3"));
        WriteMp3(Path.Combine(mediaFolder, "nested", "clip.MP3"));
        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);

        using var catalog = indexer.OpenCatalog([Path.Combine(mediaFolder, "NESTED", "clip.mp3")]);
        var songs = catalog.Entries(LibraryHubKind.Songs, LibrarySortField.Title);
        Assert.AreEqual(1, songs.Length);
        Assert.AreEqual("song.mp3", songs[0].FileName);

        var sections = catalog.Search("song", LibrarySearchFilter.All, LibrarySortField.Title, descending: false);
        Assert.AreEqual(LibraryHubKind.Songs, sections.Single().Kind);
        CollectionAssert.AreEqual(new[] { 0 }, sections[0].Entries);
        Assert.IsTrue(catalog.AvailableFilters("song").SetEquals([LibrarySearchFilter.All, LibrarySearchFilter.Songs]));
        Assert.AreEqual(0, catalog.Search("clip", LibrarySearchFilter.All, LibrarySortField.Title, descending: false).Length);
    }

    [TestMethod]
    public async Task SearchStart_OffersTheGenresOfTheLibrary()
    {
        var mediaFolder = Path.Combine(_root, "media");
        var song = Path.Combine(mediaFolder, "song.mp3");
        WriteMp3(song);
        File.WriteAllBytes(song, [.. "ID3\x03\0\0\0\0\0\x0FTCON\0\0\0\x05\0\0\0Jazz"u8, .. File.ReadAllBytes(song)]);
        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);

        using var catalog = indexer.OpenCatalog([]);
        var start = catalog.SearchStart([], day: 1);
        Assert.AreEqual("Jazz", start.Genres.Single().Name);
        Assert.AreEqual(1, start.Genres[0].SongCount);
        Assert.AreEqual(0, start.Added.Length);
    }

    [TestMethod]
    public async Task RefreshFileAsync_ShowsAnEditAndRaisesIndexChangedOnce()
    {
        var mediaFolder = Path.Combine(_root, "media");
        var song = Path.Combine(mediaFolder, "song.mp3");
        WriteMp3(song);
        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);
        var before = indexer.Items;
        var changes = 0;
        indexer.IndexChanged += (_, _) => changes++;

        File.WriteAllBytes(song, [.. "ID3\x03\0\0\0\0\0\x10TIT2\0\0\0\x06\0\0\0After"u8, .. File.ReadAllBytes(song)]);
        await indexer.RefreshFileAsync(song);
        Assert.AreEqual("After", indexer.Items.Single().Title);
        Assert.AreNotSame(before, indexer.Items);
        Assert.AreEqual(1, changes);

        await indexer.RefreshFileAsync(Path.Combine(_root, "elsewhere.mp3"));
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public async Task StartWatching_RescansAfterAFileIsAdded()
    {
        var mediaFolder = Path.Combine(_root, "media");
        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        indexer.IndexingStarted += (_, _) => started++;
        indexer.IndexingFinished += (_, _) => { if (indexer.Items.Count > 0) finished.TrySetResult(); };
        indexer.StartWatching([mediaFolder, Path.Combine(_root, "missing")]);

        WriteMp3(Path.Combine(mediaFolder, "nested", "new.mp3"));
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.AreEqual("new.mp3", indexer.Items.Single().Name);
        Assert.IsTrue(started > 0);
        Assert.IsFalse(indexer.IsIndexing);
    }

    [TestMethod]
    public async Task Dispose_DuringAScanIsSafe()
    {
        var mediaFolder = Path.Combine(_root, "media");
        for (var i = 0; i < 200; i++) WriteMp3(Path.Combine(mediaFolder, $"{i}.mp3"));
        var indexer = CreateIndexer();
        var scanning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        indexer.IndexingStarted += (_, _) => scanning.TrySetResult();
        var refresh = indexer.RefreshAsync([mediaFolder]);
        await scanning.Task;
        indexer.Dispose();
        await refresh;
        Assert.ThrowsExactly<ObjectDisposedException>(() => indexer.StartWatching([mediaFolder]));
    }

    [TestMethod]
    public async Task RefreshAsync_IgnoresMissingFolders()
    {
        var indexer = CreateIndexer();
        await indexer.RefreshAsync([Path.Combine(_root, "does-not-exist")]);

        Assert.AreEqual(0, indexer.Items.Count);
    }

    [TestMethod]
    public async Task LoadAsync_RestoresCachedIndex()
    {
        var mediaFolder = Path.Combine(_root, "media");
        WriteMp3(Path.Combine(mediaFolder, "song.mp3"));

        await CreateIndexer().RefreshAsync([mediaFolder]);

        var reloaded = CreateIndexer();
        await reloaded.LoadAsync();

        Assert.AreEqual(1, reloaded.Items.Count);
        Assert.AreEqual("song.mp3", reloaded.Items[0].Name);
    }

    [TestMethod]
    public async Task RefreshAsync_SkipsFilesThatCannotBeRead()
    {
        var mediaFolder = Path.Combine(_root, "media");
        File.WriteAllText(Path.Combine(mediaFolder, "astro.config.ts"), "export default {};");

        var indexer = Track(new LibraryIndexer(
            Path.Combine(_root, "cache", "library-index.json"),
            [".ts"]));
        await indexer.RefreshAsync([mediaFolder]);

        Assert.AreEqual(0, indexer.Items.Count);
    }

    [TestMethod]
    public async Task RefreshAsync_SkipsCorruptMp4AndKeepsOtherFiles()
    {
        var mediaFolder = Path.Combine(_root, "media");
        // An ftyp box whose size field claims ~1.3 GB.
        var corrupt = new byte[256];
        corrupt[0] = 0x52; corrupt[1] = 0x29; corrupt[2] = 0xF4; corrupt[3] = 0x50;
        corrupt[4] = (byte)'f'; corrupt[5] = (byte)'t'; corrupt[6] = (byte)'y'; corrupt[7] = (byte)'p';
        File.WriteAllBytes(Path.Combine(mediaFolder, "corrupt.m4a"), corrupt);
        File.WriteAllText(Path.Combine(mediaFolder, "notes.txt"), "plain");

        var indexer = Track(new LibraryIndexer(
            Path.Combine(_root, "cache", "library-index.json"),
            [".m4a"]));
        await indexer.RefreshAsync([mediaFolder]);

        Assert.AreEqual(0, indexer.Items.Count);
    }

    [TestMethod]
    public async Task RefreshAsync_DoesNotReportChangesForUnchangedCorruptFiles()
    {
        var mediaFolder = Path.Combine(_root, "media");
        var corrupt = new byte[256];
        corrupt[4] = (byte)'f'; corrupt[5] = (byte)'t'; corrupt[6] = (byte)'y'; corrupt[7] = (byte)'p';
        corrupt[0] = 0x52; corrupt[1] = 0x29; corrupt[2] = 0xF4; corrupt[3] = 0x50;
        File.WriteAllBytes(Path.Combine(mediaFolder, "corrupt.m4a"), corrupt);

        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);
        var savedAt = indexer.LastIndexed;

        await indexer.RefreshAsync([mediaFolder]);

        Assert.AreEqual(savedAt, indexer.LastIndexed, "An unchanged corrupt file must not trigger a rescan or save.");
    }

    [TestMethod]
    public async Task RefreshAsync_KeepsIndexingWhenAFileCannotBeOpened()
    {
        var mediaFolder = Path.Combine(_root, "media");
        var lockedPath = Path.Combine(mediaFolder, "locked.mp3");
        WriteMp3(lockedPath);
        WriteMp3(Path.Combine(mediaFolder, "song.mp3"));

        DenyReadAccess(lockedPath);
        try
        {
            var indexer = CreateIndexer();
            await indexer.RefreshAsync([mediaFolder]);

            CollectionAssert.AreEqual(new[] { "song.mp3" }, indexer.Items.Select(item => item.Name).ToArray());
        }
        finally
        {
            RestoreAccess(lockedPath);
        }
    }

    [TestMethod]
    public async Task RefreshAsync_ReusesCachedItemsWhenNothingChanged()
    {
        var mediaFolder = Path.Combine(_root, "media");
        WriteMp3(Path.Combine(mediaFolder, "song.mp3"));

        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);
        var first = indexer.Items[0];
        var cacheWrite = File.GetLastWriteTimeUtc(Path.Combine(_root, "cache", "library-index.json"));

        await Task.Delay(50);
        await indexer.RefreshAsync([mediaFolder]);

        Assert.AreSame(first, indexer.Items[0]);
        Assert.AreEqual(cacheWrite, File.GetLastWriteTimeUtc(Path.Combine(_root, "cache", "library-index.json")));
    }

    [TestMethod]
    public async Task RefreshAsync_PicksUpAddedAndRemovedFiles()
    {
        var mediaFolder = Path.Combine(_root, "media");
        var removedPath = Path.Combine(mediaFolder, "removed.mp3");
        WriteMp3(removedPath);

        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);

        WriteMp3(Path.Combine(mediaFolder, "added.mp3"));
        File.Delete(removedPath);
        await indexer.RefreshAsync([mediaFolder]);

        CollectionAssert.AreEqual(new[] { "added.mp3" }, indexer.Items.Select(item => item.Name).ToArray());
    }

    [TestMethod]
    public async Task RefreshAsync_RaisesIndexingFinishedEvenWithoutChanges()
    {
        var mediaFolder = Path.Combine(_root, "media");
        WriteMp3(Path.Combine(mediaFolder, "song.mp3"));

        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);

        var finished = 0;
        indexer.IndexingFinished += (_, _) => finished++;
        await indexer.RefreshAsync([mediaFolder]);

        Assert.AreEqual(1, finished);
        Assert.IsFalse(indexer.IsIndexing);
    }

    [TestMethod]
    public async Task RefreshAsync_DeduplicatesOverlappingFolders()
    {
        var mediaFolder = Path.Combine(_root, "media");
        WriteMp3(Path.Combine(mediaFolder, "nested", "song.mp3"));

        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder, Path.Combine(mediaFolder, "nested")]);

        Assert.AreEqual(1, indexer.Items.Count);
    }

    [TestMethod]
    public async Task QueryPage_ReturnsPagedAndFilteredResults()
    {
        var mediaFolder = Path.Combine(_root, "media");
        WriteMp3(Path.Combine(mediaFolder, "alpha.mp3"));
        WriteMp3(Path.Combine(mediaFolder, "beta.mp3"));
        WriteMp3(Path.Combine(mediaFolder, "gamma.mp3"));

        var indexer = CreateIndexer();
        await indexer.RefreshAsync([mediaFolder]);

        var page1 = indexer.QueryPage(0, 2, null, out var totalAll);
        Assert.AreEqual(3, totalAll);
        Assert.AreEqual(2, page1.Count);

        var filtered = indexer.QueryPage(0, 10, "beta", out var totalFiltered);
        Assert.AreEqual(1, totalFiltered);
        Assert.AreEqual("beta.mp3", filtered[0].Name);
    }

    // Writes a small MPEG-1 Layer III file (repeated silent frames) that can be parsed.
    private static void WriteMp3(string path)
    {
        const int frameLength = 417; // 144 * 128000 / 44100
        var frame = new byte[frameLength];
        frame[0] = 0xFF;
        frame[1] = 0xFB;
        frame[2] = 0x90;
        frame[3] = 0x00;

        using var stream = File.Create(path);
        for (var i = 0; i < 20; i++) stream.Write(frame);
    }

    private static void DenyReadAccess(string path)
    {
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        RunIcacls($"\"{path}\" /deny \"{user}\":(R)");
    }

    private static void RestoreAccess(string path)
    {
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        RunIcacls($"\"{path}\" /remove:d \"{user}\"");
    }

    private static void RunIcacls(string arguments)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("icacls", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not start icacls.");
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"icacls failed with exit code {process.ExitCode}.");
    }

    private LibraryIndexer CreateIndexer() => Track(new(
        Path.Combine(_root, "cache", "library-index.json"),
        [".mp3", ".mkv"]));

    private LibraryIndexer Track(LibraryIndexer indexer)
    {
        _indexers.Add(indexer);
        return indexer;
    }
}
