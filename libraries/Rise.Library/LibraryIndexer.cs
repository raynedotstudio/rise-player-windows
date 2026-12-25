using Rise.Library.Native;

namespace Rise.Library;

/// <summary>
/// Scans library folders for supported media files and keeps them in the shared core's SQLite index.
/// Has no dependency on the host application so it can be used by content hub extensions.
/// </summary>
public sealed class LibraryIndexer : IDisposable
{
    private readonly string _cachePath;
    private readonly string[] _extensions;
    private readonly object _openLock = new();
    private RiseLibraryIndex? _db;
    private bool _disposed;

    public LibraryIndexer(string cachePath, IEnumerable<string> extensions)
    {
        _cachePath = cachePath;
        _extensions = extensions.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Watches these folders, instead of any before, and rescans them only after a file in them is created, changed,
    /// renamed or deleted.
    /// </summary>
    public void StartWatching(IEnumerable<string> folders) => EnsureDb().Watch(folders, _extensions);

    public IReadOnlyList<IndexedMediaItem> Items { get; private set; } = Array.Empty<IndexedMediaItem>();

    public DateTimeOffset? LastIndexed { get; private set; }

    public bool IsIndexing { get; private set; }

    // The events below come on the thread that scans.

    // Raised whenever the items change, and also after a refresh that found no changes, so open pages can re-render.
    public event EventHandler? IndexChanged;

    // Raised when a refresh starts, so pages can show a busy state.
    public event EventHandler? IndexingStarted;

    // Raised when a refresh completes, whether or not any file changed.
    public event EventHandler? IndexingFinished;

    // Raised when a background rescan fails. The last good index is kept.
    public event EventHandler<Exception>? IndexingFailed;

    /// <summary>
    /// Loads the previously cached index from SQLite, if one exists.
    /// </summary>
    public Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_cachePath)) return Task.CompletedTask;

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var db = EnsureDb();
            Items = db.Query(0, 0, null, out _);
            LastIndexed = db.LastIndexed;
            IndexChanged?.Invoke(this, EventArgs.Empty);
        }, cancellationToken);
    }

    /// <summary>
    /// Queries a page of the index, optionally filtered, without loading the whole table.
    /// </summary>
    public IReadOnlyList<IndexedMediaItem> QueryPage(int offset, int limit, string? search, out int totalCount) =>
        EnsureDb().Query(offset, limit, search, out totalCount);

    /// <summary>
    /// Builds the browsable library (sections, search) from the index plus <paramref name="extraSongs"/>, songs with
    /// no file such as a streaming service's library, leaving out <paramref name="hiddenPaths"/>.
    /// The caller owns the result; build a new one after <see cref="IndexChanged"/>.
    /// </summary>
    public RiseHubCatalog OpenCatalog(IEnumerable<string> hiddenPaths, RiseClient? streaming = null) =>
        EnsureDb().OpenCatalog(hiddenPaths, streaming);

    /// <summary>
    /// Rescans the folders; the index changes only when files were added, modified or removed.
    /// </summary>
    public Task RefreshAsync(IEnumerable<string> folders, CancellationToken cancellationToken = default)
    {
        var folderList = folders.ToArray();
        return Task.Run(() => EnsureDb().Scan(folderList, _extensions), cancellationToken);
    }

    /// <summary>
    /// Reads a file again that has just been edited, so pages show it without waiting for the folders to be scanned.
    /// Does nothing for a file that is not in the library.
    /// </summary>
    public Task RefreshFileAsync(string path) => Task.Run(() => EnsureDb().Refresh([path]));

    private void OnScan(RiseLibraryEvent happened, string? problem)
    {
        switch (happened)
        {
            case RiseLibraryEvent.Started:
                IsIndexing = true;
                IndexingStarted?.Invoke(this, EventArgs.Empty);
                break;
            case RiseLibraryEvent.Unchanged or RiseLibraryEvent.Changed:
                Reload(happened == RiseLibraryEvent.Changed);
                break;
            case RiseLibraryEvent.Finished:
                IsIndexing = false;
                IndexingFinished?.Invoke(this, EventArgs.Empty);
                break;
            case RiseLibraryEvent.Failed:
                IndexingFailed?.Invoke(this, new InvalidOperationException(problem));
                break;
        }
    }

    private void Reload(bool changed)
    {
        try
        {
            var db = EnsureDb();
            if (changed || Items.Count == 0) Items = db.Query(0, 0, null, out _);
            LastIndexed = db.LastIndexed ?? LastIndexed;
        }
        catch (RiseCoreException ex)
        {
            IndexingFailed?.Invoke(this, ex);
            return;
        }
        IndexChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The index itself, for other parts of the shared core that read from it.</summary>
    /// <exception cref="RiseCoreException">The database could not be opened.</exception>
    public RiseLibraryIndex Index => EnsureDb();

    // Opens the index on first use. Throws RiseCoreException when the database cannot be opened.
    private RiseLibraryIndex EnsureDb()
    {
        lock (_openLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _db ??= RiseLibraryIndex.Open(_cachePath, OnScan);
        }
    }

    public void Dispose()
    {
        RiseLibraryIndex? db;
        lock (_openLock)
        {
            _disposed = true;
            db = _db;
            _db = null;
        }
        // Outside the lock: this waits for a scan's event to be handled, which may ask for the index.
        db?.Dispose();
    }
}
