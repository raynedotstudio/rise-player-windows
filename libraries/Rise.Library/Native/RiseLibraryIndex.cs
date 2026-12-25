using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>Owns a native library index. Passed by reference so a call in flight keeps it alive.</summary>
internal sealed class LibraryIndexHandle : SafeHandle
{
    public LibraryIndexHandle() : base(0, ownsHandle: true) { }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        RiseNative.rise_library_close(handle);
        return true;
    }
}

/// <summary>How a scan goes. Mirrors <c>RiseLibraryEvent</c>.</summary>
public enum RiseLibraryEvent
{
    Started = 0,
    /// <summary>The index is up to date, and no different.</summary>
    Unchanged = 1,
    /// <summary>The index is up to date, and different.</summary>
    Changed = 2,
    Finished = 3,
    /// <summary>A scan that a change in the folders set off did not work. The index is as it was.</summary>
    Failed = 4,
}

/// <summary>
/// The persistent, SQLite-backed library index. Thread-safe: queries run alongside a scan and see
/// its result once it commits.
/// </summary>
public sealed unsafe class RiseLibraryIndex : IDisposable
{
    private readonly LibraryIndexHandle _handle;
    private GCHandle _listener;

    private RiseLibraryIndex(LibraryIndexHandle handle) => _handle = handle;

    internal LibraryIndexHandle Handle => _handle;

    /// <summary>
    /// Opens (creating if needed) the index at <paramref name="dbPath"/>. <paramref name="listener"/> is told of every
    /// scan, on the thread that scans, and with why when one failed. It may read from the index, but not scan or close it.
    /// </summary>
    /// <exception cref="RiseCoreException">The database could not be opened.</exception>
    public static RiseLibraryIndex Open(string dbPath, Action<RiseLibraryEvent, string?> listener)
    {
        Check(RiseNative.rise_library_open(dbPath, out var raw));
        var handle = new LibraryIndexHandle();
        Marshal.InitHandle(handle, raw);
        var index = new RiseLibraryIndex(handle) { _listener = GCHandle.Alloc(listener) };
        try
        {
            Check(RiseNative.rise_library_listen(handle, &OnEvent, GCHandle.ToIntPtr(index._listener)));
            return index;
        }
        catch
        {
            index.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Scans the folders again whenever something in them has changed and they have been still for a moment, instead of
    /// those watched before. Folders that are not there are passed over.
    /// </summary>
    public void Watch(IEnumerable<string> folders, IEnumerable<string>? extensions = null) => Check(RiseNative.rise_library_watch(
        _handle, Json(new ScanRequestDto(folders.ToArray(), extensions?.ToArray()), RiseJsonContext.Default.ScanRequestDto)));

    /// <summary>
    /// Brings the index in line with the files under <paramref name="folders"/>. Blocking; call it
    /// off the UI thread. <paramref name="extensions"/> defaults to every playable format.
    /// </summary>
    public ScanSummary Scan(IEnumerable<string> folders, IEnumerable<string>? extensions = null)
    {
        var request = Json(new ScanRequestDto(folders.ToArray(), extensions?.ToArray()), RiseJsonContext.Default.ScanRequestDto);
        Check(RiseNative.rise_library_scan(_handle, request, out var summary));
        return TakeJson(summary, RiseJsonContext.Default.ScanSummary);
    }

    /// <summary>
    /// Reads files again that the app has just edited, without scanning their folders. The listener is told
    /// <see cref="RiseLibraryEvent.Changed"/> when something is different. Blocking; call it off the UI thread.
    /// </summary>
    public void Refresh(IEnumerable<string> paths) =>
        Check(RiseNative.rise_library_refresh(_handle, Json(paths.ToArray(), RiseJsonContext.Default.StringArray)));

    /// <summary>
    /// A page of items ordered by file name. <paramref name="limit"/> 0 means all; a non-blank
    /// <paramref name="search"/> keeps items whose name, title, album or artist contains it.
    /// </summary>
    public IReadOnlyList<IndexedMediaItem> Query(int offset, int limit, string? search, out int totalCount)
    {
        Check(RiseNative.rise_library_query(_handle, (nuint)Math.Max(0, offset), (nuint)Math.Max(0, limit), search, out var json));
        var page = TakeJson(json, RiseJsonContext.Default.ItemPageDto);
        totalCount = page.Total;
        return Array.ConvertAll(page.Items, ToItem);
    }

    /// <summary>When the last scan that changed anything finished, or null if never scanned.</summary>
    public DateTimeOffset? LastIndexed
    {
        get
        {
            var status = RiseNative.rise_library_last_indexed(_handle, out var ms);
            if (status == RiseStatus.NotFound) return null;
            Check(status);
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
        }
    }

    /// <summary>
    /// Builds the browsable library from everything indexed plus <paramref name="extraSongs"/>, leaving out <paramref name="hiddenPaths"/>.
    /// </summary>
    public RiseHubCatalog OpenCatalog(IEnumerable<string> hiddenPaths, RiseClient? streaming = null) =>
        RiseHubCatalog.Open(_handle, hiddenPaths, streaming);

    public void Dispose()
    {
        if (_handle.IsClosed) return;
        // Waits for a call to the listener to return; a scan still going on then ends unheard.
        RiseNative.rise_library_listen(_handle, null, 0);
        _handle.Dispose();
        if (_listener.IsAllocated) _listener.Free();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnEvent(nint context, RiseLibraryEvent happened, byte* problem)
    {
        try
        {
            (GCHandle.FromIntPtr(context).Target as Action<RiseLibraryEvent, string?>)?.Invoke(happened, Marshal.PtrToStringUTF8((nint)problem));
        }
        catch (Exception ex)
        {
            // Nothing may be thrown into the thread that scans.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static IndexedMediaItem ToItem(IndexedItemDto item) => new(
        Path: item.Path,
        Name: item.Name,
        Extension: item.Extension,
        SizeBytes: item.SizeBytes,
        Modified: DateTimeOffset.FromUnixTimeMilliseconds(item.ModifiedMs).ToLocalTime(),
        Title: item.Title,
        Album: item.Album,
        Artist: item.Artist,
        Genre: item.Genre,
        Year: item.Year,
        Duration: TimeSpan.FromMilliseconds(item.DurationMs),
        Created: DateTimeOffset.FromUnixTimeMilliseconds(item.CreatedMs).ToLocalTime(),
        Rating: item.Rating,
        TrackNumber: item.TrackNumber);
}
