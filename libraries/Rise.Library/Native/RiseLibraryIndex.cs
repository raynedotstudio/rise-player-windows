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

/// <summary>
/// The persistent, SQLite-backed library index. Thread-safe: queries run alongside a scan and see
/// its result once it commits.
/// </summary>
public sealed class RiseLibraryIndex : IDisposable
{
    private readonly LibraryIndexHandle _handle;

    private RiseLibraryIndex(LibraryIndexHandle handle) => _handle = handle;

    /// <summary>Opens (creating if needed) the index at <paramref name="dbPath"/>.</summary>
    /// <exception cref="RiseCoreException">The database could not be opened.</exception>
    public static RiseLibraryIndex Open(string dbPath)
    {
        Check(RiseNative.rise_library_open(dbPath, out var raw));
        var handle = new LibraryIndexHandle();
        Marshal.InitHandle(handle, raw);
        return new RiseLibraryIndex(handle);
    }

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
    public RiseHubCatalog OpenCatalog(IEnumerable<string> hiddenPaths, IEnumerable<RemoteLibrarySong>? extraSongs = null) =>
        RiseHubCatalog.Open(_handle, hiddenPaths, extraSongs ?? Array.Empty<RemoteLibrarySong>());

    public void Dispose() => _handle.Dispose();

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
