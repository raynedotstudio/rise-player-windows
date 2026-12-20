using Rise.Library.Native;

namespace Rise.Library;

/// <summary>
/// Scans library folders for supported media files and persists the index in a native Rust SQLite engine.
/// Has no dependency on the host application so it can be used by content hub extensions.
/// </summary>
public sealed class LibraryIndexer : IDisposable
{
    private static readonly TimeSpan WatchDebounce = TimeSpan.FromSeconds(2);

    private readonly string _cachePath;
    private readonly string[] _extensions;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly object _watchLock = new();
    private readonly List<FileSystemWatcher> _watchers = new();
    private CancellationTokenSource? _debounce;
    private string[] _watchedFolders = Array.Empty<string>();
    private RiseCoreNative.LibraryHandle? _db;

    public LibraryIndexer(string cachePath, IEnumerable<string> extensions)
    {
        _cachePath = cachePath;
        _extensions = extensions.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// Watches the folders and rescans only after a file in them is created, changed, renamed or deleted.
    /// Nothing is scanned while the folders stay unchanged.
    /// </summary>
    public void StartWatching(IEnumerable<string> folders)
    {
        lock (_watchLock)
        {
            StopWatchingLocked();
            _watchedFolders = folders.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var folder in _watchedFolders)
            {
                if (!Directory.Exists(folder)) continue;

                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = false,
                };
                watcher.Created += OnFileSystemChanged;
                watcher.Changed += OnFileSystemChanged;
                watcher.Deleted += OnFileSystemChanged;
                watcher.Renamed += OnFileSystemChanged;
                watcher.Error += (_, _) => ScheduleRefresh();
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
        }
    }

    /// <summary>
    /// Stops watching the folders and cancels any pending refresh.
    /// </summary>
    public void StopWatching()
    {
        lock (_watchLock) StopWatchingLocked();
    }

    private void StopWatchingLocked()
    {
        foreach (var watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
        _debounce?.Cancel();
        _debounce?.Dispose();
        _debounce = null;
    }

    private void OnFileSystemChanged(object sender, FileSystemEventArgs e) => ScheduleRefresh();

    // Coalesces bursts of file events (copying an album fires many) into one rescan after things settle.
    private void ScheduleRefresh()
    {
        CancellationToken token;
        lock (_watchLock)
        {
            _debounce?.Cancel();
            _debounce?.Dispose();
            _debounce = new CancellationTokenSource();
            token = _debounce.Token;
        }

        _ = DebouncedRefreshAsync(token);
    }

    private async Task DebouncedRefreshAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(WatchDebounce, token);
            string[] folders;
            lock (_watchLock) folders = _watchedFolders;
            await RefreshAsync(folders);
        }
        catch (OperationCanceledException)
        {
            // A newer change arrived before the delay ended, so that one will refresh instead.
        }
        catch (Exception ex)
        {
            // The last good index is kept; the failure is reported so the user can see it.
            IndexingFailed?.Invoke(this, ex);
        }
    }

    public IReadOnlyList<IndexedMediaItem> Items { get; private set; } = Array.Empty<IndexedMediaItem>();

    public DateTimeOffset? LastIndexed { get; private set; }

    public bool IsIndexing { get; private set; }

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
            if (db is null) return;

            Items = RiseCoreNative.QueryItems(db, 0, 0, null, out _);
            LastIndexed = RiseCoreNative.GetLastIndexed(db);
            IndexChanged?.Invoke(this, EventArgs.Empty);
        }, cancellationToken);
    }

    /// <summary>
    /// Queries a pre-paged, optionally filtered slice directly from the Rust SQLite index without loading the full table.
    /// </summary>
    public IReadOnlyList<IndexedMediaItem> QueryPage(int offset, int limit, string? search, out int totalCount)
    {
        var db = EnsureDb();
        if (db is null)
        {
            totalCount = 0;
            return Array.Empty<IndexedMediaItem>();
        }
        return RiseCoreNative.QueryItems(db, offset, limit, search, out totalCount);
    }

    /// <summary>
    /// Rescans the given folders in native Rust and updates the SQLite index only when files were added, modified, or removed.
    /// </summary>
    public async Task RefreshAsync(IEnumerable<string> folders, CancellationToken cancellationToken = default)
    {
        var folderList = folders.ToArray();
        await _refreshGate.WaitAsync(cancellationToken);
        IsIndexing = true;
        IndexingStarted?.Invoke(this, EventArgs.Empty);
        try
        {
            var (changed, nextItems, lastIndexed) = await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var db = EnsureDb() ?? throw new InvalidOperationException($"Unable to open library database at '{_cachePath}'.");
                if (!RiseCoreNative.ScanLibrary(db, folderList, _extensions, out var didChange))
                    throw new InvalidOperationException("Native library scan failed.");

                var loaded = didChange || Items.Count == 0
                    ? RiseCoreNative.QueryItems(db, 0, 0, null, out _)
                    : Items;
                var indexedAt = RiseCoreNative.GetLastIndexed(db) ?? LastIndexed;
                return (didChange, loaded, indexedAt);
            }, cancellationToken);

            if (changed || Items.Count == 0)
                Items = nextItems;

            LastIndexed = lastIndexed;
            IndexChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            IsIndexing = false;
            _refreshGate.Release();
            IndexingFinished?.Invoke(this, EventArgs.Empty);
        }
    }

    private RiseCoreNative.LibraryHandle? EnsureDb()
    {
        lock (_watchLock)
        {
            if (_db is { IsInvalid: false, IsClosed: false }) return _db;
            _db = RiseCoreNative.OpenLibrary(_cachePath);
            return _db;
        }
    }

    public void Dispose()
    {
        StopWatching();
        lock (_watchLock)
        {
            _db?.Dispose();
            _db = null;
        }
        _refreshGate.Dispose();
    }
}
