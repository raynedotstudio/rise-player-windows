using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>Owns a native hub catalog.</summary>
internal sealed class HubCatalogHandle : SafeHandle
{
    public HubCatalogHandle() : base(0, ownsHandle: true) { }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        RiseNative.rise_hub_catalog_close(handle);
        return true;
    }
}

/// <summary>
/// One row on a library page: a single file for songs and videos, a group of files for albums and
/// artists. Times are Unix epoch milliseconds. <see cref="ArtworkUrl"/> is the cover of a song or album from a streaming
/// service, which has no file to read one from. <see cref="Source"/> is everywhere it can be played from, in the bits of
/// <c>rise-player-core/rise-core/src/media/source.rs</c>. <see cref="InLibrary"/> is false for a link to a service that was put in a
/// playlist by hand.
/// </summary>
public sealed record HubEntry(
    string Title,
    string Album,
    string Artist,
    string Genre,
    uint Year,
    uint TrackNumber,
    int TrackCount,
    long CreatedMs,
    long ModifiedMs,
    long DurationMs,
    double? Rating,
    string FileName,
    string[] Paths,
    bool IsVideo,
    string? ArtworkUrl,
    int Source,
    bool InLibrary)
{
    /// <summary>
    /// The song's copies in the other places that have it, such as a streaming service's library. For an album, artist
    /// or genre it is one song from each place that <see cref="Paths"/> has none of.
    /// </summary>
    // Left out by the library when there are none, which reads as null.
    public string[] Elsewhere { get => field ?? []; init; }
}

/// <summary>An artist like another.</summary>
/// <param name="Paths">Their songs in the library; empty for one who is not in it.</param>
public sealed record RelatedArtist(string Name, string[] Paths);

/// <summary>Where songs are.</summary>
public enum HubSource
{
    /// <summary>Files on this computer.</summary>
    Local,
    /// <summary>The listener's libraries on streaming services.</summary>
    Streaming,
    AppleMusic,
    Spotify,
}

/// <summary>
/// Narrows a section to one artist's files, to a fixed set of files (both compared without regard to case), to one source
/// or by a filter.
/// </summary>
public sealed record HubScope(string? Artist = null, IReadOnlyCollection<string>? Paths = null, HubSource? Source = null, HubFilter? Filter = null);

/// <summary>
/// What a page is filtered by. A song or video has to have all of it; an album or artist stays whole when any of its songs has.
/// </summary>
public sealed record HubFilter
{
    /// <summary>Only these files, such as the favourites.</summary>
    public string[]? Among { get; init; }
    public string? Genre { get; init; }
    /// <summary>The first year of one, such as 1990.</summary>
    public uint? Decade { get; init; }
    public long? AddedSinceMs { get; init; }
    public double? MinRating { get; init; }
    public long? MinLengthMs { get; init; }
    /// <summary>Shorter than this.</summary>
    public long? MaxLengthMs { get; init; }
}

/// <summary>What a section can be filtered by: only what it has.</summary>
/// <param name="Decades">The latest first.</param>
public sealed record FilterChoices(string[] Genres, uint[] Decades, bool HasRatings);

/// <summary>A genre to look around in.</summary>
/// <param name="Sample">A song of it whose cover stands for it.</param>
public sealed record StartGenre(string Name, int SongCount, HubEntry Sample);

/// <summary>What the search page offers from the library before anything is searched for.</summary>
/// <param name="Genres">Those with the most songs, the largest first.</param>
/// <param name="Added">The albums that came last, the latest first; none in a small library.</param>
/// <param name="Artists">Some that were not played lately. They, like the albums, are others every day.</param>
public sealed record SearchStart(StartGenre[] Genres, HubEntry[] Added, HubEntry[] Artists, HubEntry[] Albums);

/// <summary>The matches in one section, as positions into that section's unsorted <see cref="RiseHubCatalog.Entries"/>.</summary>
public sealed record HubSearchSection(LibraryHubKind Kind, int[] Entries);

/// <summary>
/// The library as its pages see it: songs, albums, artists and videos built from the index once
/// per change, with hidden files left out, plus search over them. Thread-safe.
/// </summary>
public sealed class RiseHubCatalog : IDisposable
{
    private readonly HubCatalogHandle _handle;

    internal HubCatalogHandle Owned => _handle;

    private RiseHubCatalog(HubCatalogHandle handle) => _handle = handle;

    internal static RiseHubCatalog Open(LibraryIndexHandle library, IEnumerable<string> hiddenPaths, RiseClient? client)
    {
        var hidden = Json(hiddenPaths.ToArray(), RiseJsonContext.Default.StringArray);
        Check(client is null
            ? RiseNative.rise_hub_catalog_open(library, hidden, 0, out var raw)
            : RiseNative.rise_hub_catalog_open(library, hidden, client.Owned, out raw));
        var handle = new HubCatalogHandle();
        Marshal.InitHandle(handle, raw);
        return new RiseHubCatalog(handle);
    }

    /// <summary>
    /// A section's entries. Without <paramref name="sort"/> they keep index order, which is the order
    /// <see cref="Search"/> positions refer to. Strings sort without regard to case; ties keep index order.
    /// </summary>
    public HubEntry[] Entries(LibraryHubKind kind, LibrarySortField? sort = null, bool descending = false, HubScope? scope = null)
    {
        var request = new HubEntriesRequestDto(
            Wire(kind),
            sort is { } field ? Wire(field) : null,
            descending,
            scope is null ? null : new HubScopeDto(scope.Artist, scope.Paths?.ToArray(), scope.Source is { } source ? Wire(source) : null, scope.Filter));
        Check(RiseNative.rise_hub_catalog_entries(_handle, Json(request, RiseJsonContext.Default.HubEntriesRequestDto), out var json));
        return TakeJson(json, RiseJsonContext.Default.HubEntryArray);
    }

    /// <summary>One entry per path, in order, for a playlist. Files the index does not know get an entry named after the file.</summary>
    public HubEntry[] RowsForPaths(IEnumerable<string> paths)
    {
        Check(RiseNative.rise_hub_catalog_rows_for_paths(_handle, Json(paths.ToArray(), RiseJsonContext.Default.StringArray), out var json));
        return TakeJson(json, RiseJsonContext.Default.HubEntryArray);
    }

    /// <summary>
    /// The artists named by <paramref name="credits"/> (one credit per song, such as "Anne-Marie &amp; Little Mix"),
    /// the most credited first. The songs need not be in the library.
    /// </summary>
    public string[] ArtistsIn(IEnumerable<string> credits)
    {
        Check(RiseNative.rise_hub_catalog_artists_in(_handle, Json(credits.ToArray(), RiseJsonContext.Default.StringArray), out var json));
        return TakeJson(json, RiseJsonContext.Default.StringArray);
    }

    /// <summary>
    /// Every artist of a song, in order: those its credit names, and guests that only its title does. The song need not be
    /// in the library.
    /// </summary>
    public string[] ArtistsOf(string title, string credit) =>
        Ask("artistsOf", new RiseArguments().Add("title", title).Add("credit", credit), RiseJsonContext.Default.StringArray) ?? [];

    /// <summary>
    /// The artists who appear on an album by <paramref name="albumArtist"/> without it being theirs, the most credited
    /// first. A guest is named by a song's artist or in its title, such as "Hall of Fame (feat. will.i.am)".
    /// </summary>
    public string[] FeaturedOn(string albumArtist, IEnumerable<string> titles, IEnumerable<string> credits) =>
        Ask("featuredOn", new RiseArguments().Add("albumArtist", albumArtist)
            .Add("titles", titles.ToArray(), RiseJsonContext.Default.StringArray)
            .Add("credits", credits.ToArray(), RiseJsonContext.Default.StringArray), RiseJsonContext.Default.StringArray) ?? [];

    /// <summary>The album that holds any of these songs, or else the one of this name.</summary>
    public HubEntry? FindAlbum(IEnumerable<string> songs, string title, string artist) =>
        Ask("findAlbum", Songs(songs).Add("title", title).Add("artist", artist), RiseJsonContext.Default.HubEntry);

    /// <summary>The songs of an album, in its order.</summary>
    public HubEntry[] AlbumSongs(IEnumerable<string> songs) => Ask("albumSongs", Songs(songs), RiseJsonContext.Default.HubEntryArray) ?? [];

    /// <summary>
    /// The album that a page is of after its songs, <paramref name="title"/> until then, were edited. Null when the last of
    /// them has gone.
    /// </summary>
    public HubEntry? AlbumAfterEdit(IEnumerable<string> songs, string title) =>
        Ask("albumAfterEdit", Songs(songs).Add("title", title), RiseJsonContext.Default.HubEntry);

    /// <summary>The artist someone a song credits is, however the name is written; null when the library has none by them.</summary>
    public string? Person(string name) => Ask("person", new RiseArguments().Add("name", name), RiseJsonContext.Default.String);

    /// <summary>The artist whose page a song opens when it credits several; null when it is not in the library.</summary>
    public string? LeadArtist(IEnumerable<string> songs, string credit) =>
        Ask("leadArtist", Songs(songs).Add("credit", credit), RiseJsonContext.Default.String);

    /// <summary>
    /// The artists to show with one: those of the library with songs of a genre, and then those a service says are similar.
    /// </summary>
    public RelatedArtist[] RelatedArtists(string artist, string? genre, IEnumerable<string> similar) =>
        Ask("relatedArtists", new RiseArguments().Add("artist", artist).Add("genre", genre)
            .Add("similar", similar.ToArray(), RiseJsonContext.Default.StringArray), RiseJsonContext.Default.RelatedArtistArray) ?? [];

    /// <summary>What there is to filter a section by.</summary>
    public FilterChoices FilterChoices(LibraryHubKind kind) =>
        Ask("filterChoices", new RiseArguments().Add("kind", Wire(kind)), RiseJsonContext.Default.FilterChoices)!;

    /// <summary>What to offer before anything is searched for.</summary>
    /// <param name="recent">The paths of what was played lately, which is not suggested again.</param>
    /// <param name="day">Counts the days.</param>
    public SearchStart SearchStart(IEnumerable<string> recent, int day) =>
        Ask("searchStart", new RiseArguments().Add("request", new SearchStartRequestDto(recent.ToArray(), day), RiseJsonContext.Default.SearchStartRequestDto),
            RiseJsonContext.Default.SearchStart)!;

    private static RiseArguments Songs(IEnumerable<string> paths) =>
        new RiseArguments().Add("songs", paths.ToArray(), RiseJsonContext.Default.StringArray);

    private unsafe T? Ask<T>(string method, RiseArguments arguments, JsonTypeInfo<T> type)
    {
        fixed (byte* args = arguments.Finish())
        {
            Check(RiseNative.rise_hub_catalog_call(_handle, method, args, out var answer));
            return TakeJson(answer, type);
        }
    }

    /// <summary>
    /// Matches <paramref name="query"/> against the sections <paramref name="filter"/> includes. On
    /// <see cref="LibrarySearchFilter.All"/> sections and entries are ranked by relevance; otherwise entries follow the sort.
    /// </summary>
    public HubSearchSection[] Search(string query, LibrarySearchFilter filter, LibrarySortField sort, bool descending)
    {
        var request = new HubSearchRequestDto(query, Wire(filter), Wire(sort), descending);
        Check(RiseNative.rise_hub_catalog_search(_handle, Json(request, RiseJsonContext.Default.HubSearchRequestDto), out var json));
        return TakeJson(json, RiseJsonContext.Default.HubSearchSectionDtoArray)
            .Select(section => new HubSearchSection(Parse<LibraryHubKind>(section.Kind), section.Entries))
            .ToArray();
    }

    /// <summary>The filters with any match for <paramref name="query"/>; every filter when nothing is typed.</summary>
    public IReadOnlySet<LibrarySearchFilter> AvailableFilters(string query)
    {
        Check(RiseNative.rise_hub_catalog_available_filters(_handle, query, out var json));
        return TakeJson(json, RiseJsonContext.Default.StringArray).Select(Parse<LibrarySearchFilter>).ToHashSet();
    }

    /// <summary>Records lyrics for a song so search can match them. LRC timestamps are ignored; blank text forgets them.</summary>
    public void SetLyrics(string path, string text) => Check(RiseNative.rise_hub_catalog_set_lyrics(_handle, path, text));

    /// <summary>
    /// Reads lyrics stored next to each song (<c>.elrc</c>, <c>.lrc</c>, <c>.txt</c>) and returns the songs still
    /// without lyrics, for lookups the core cannot do. Reads files, so call it off the UI thread.
    /// </summary>
    public string[] IndexSidecarLyrics()
    {
        Check(RiseNative.rise_hub_catalog_index_sidecar_lyrics(_handle, out var json));
        return TakeJson(json, RiseJsonContext.Default.StringArray);
    }

    public void Dispose() => _handle.Dispose();

    // The core names enum values in camelCase.
    private static string Wire<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private static T Parse<T>(string value) where T : struct, Enum => Enum.Parse<T>(value, ignoreCase: true);
}

internal sealed record HubScopeDto(string? Artist, string[]? Paths, string? Source, HubFilter? Filter);

internal sealed record HubEntriesRequestDto(
    string Kind,
    string? Sort,
    bool Descending,
    HubScopeDto? Scope);

internal sealed record HubSearchRequestDto(string Query, string Filter, string Sort, bool Descending);

internal sealed record SearchStartRequestDto(string[] Recent, int Day);

internal sealed record HubSearchSectionDto(string Kind, int[] Entries);
