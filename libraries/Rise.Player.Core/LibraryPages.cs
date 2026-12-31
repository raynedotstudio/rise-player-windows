using System.Text.Json;
using Rise.Library;
using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>Rows of a page that belong together, as positions in its list.</summary>
/// <param name="Key">A text or a number, as <c>rise-player-core/rise-core/src/library/groups.rs</c> says; null when it is not known.</param>
internal sealed record RowGroup(JsonElement Key, int[] Rows);

/// <summary>A letter to jump to, and the group it is of, if any item starts with it.</summary>
internal sealed record RowLetter(string Letter, int? Group);

internal sealed record TitleGroups(RowGroup[] Groups, RowLetter[] Letters);

internal sealed record AlbumOrderSong(string Album, uint TrackNumber, string Title);

/// <summary>A range of lengths in whole minutes; the end is not in it.</summary>
internal sealed record LengthRange(int? From, int? To);

/// <summary>What a filter menu offers whatever the library has.</summary>
internal sealed record UsualFilters(int[] AddedDays, int[] Ratings, LengthRange[] Lengths);

internal sealed record PageGrouping(string By, bool Descending);

/// <summary>How the library pages are arranged, and which rules their menus go by.</summary>
internal static class LibraryPages
{
    internal static RowGroup[] Group(string[] texts, string by, LibraryHubKind kind, bool descending) =>
        Group(With("rows", texts, Json.StringArray), by, kind, descending);

    internal static RowGroup[] Group(long[] numbers, string by, LibraryHubKind kind, bool descending) =>
        Group(With("rows", numbers, Json.Int64Array), by, kind, descending);

    private static RowGroup[] Group(RiseArguments rows, string by, LibraryHubKind kind, bool descending) =>
        Ask("library.group", rows.Add("by", by).Add("kind", NameOf(kind)).Add("descending", descending), Json.RowGroupArray)!;

    internal static TitleGroups GroupByTitle(string[] titles, bool descending) =>
        Ask("library.groupByTitle", With("rows", titles, Json.StringArray).Add("descending", descending), Json.TitleGroups)!;

    /// <summary>An artist's songs by album, each in the order of the album.</summary>
    internal static RowGroup[] GroupByAlbum(IEnumerable<AlbumOrderSong> songs) =>
        Ask("library.byAlbum", With("songs", songs.ToArray(), Json.AlbumOrderSongArray), Json.RowGroupArray)!;

    /// <summary>The positions of names in alphabetical order, with <paramref name="first"/> before the rest either way.</summary>
    internal static int[] ByName(IEnumerable<string> names, bool descending = false, int[]? first = null) =>
        Ask("library.byName", With("names", names.ToArray(), Json.StringArray).Add("first", first ?? [], Json.Int32Array)
            .Add("descending", descending), Json.Int32Array)!;

    /// <summary>Items in alphabetical order.</summary>
    internal static List<T> ByName<T>(IReadOnlyList<T> items, Func<T, string> name) =>
        [.. ByName(items.Select(name)).Select(at => items[at])];

    /// <summary>Whether groups go down at first, in a list with this sort.</summary>
    internal static bool StartsDescending(string by, LibrarySortField sort, bool descending) =>
        Ask("library.startsDescending", With("by", by).Add("sort", NameOf(sort)).Add("descending", descending), Json.Boolean);

    /// <summary>The grouping once a list is sorted another way.</summary>
    internal static PageGrouping AfterSort(PageGrouping grouping, LibrarySortField before, LibrarySortField sort, bool descending) =>
        Ask("library.afterSort", With("grouping", grouping, Json.PageGrouping).Add("before", NameOf(before)).Add("sort", NameOf(sort))
            .Add("descending", descending), Json.PageGrouping)!;

    internal static UsualFilters UsualFilters(LibraryHubKind kind) => Ask("library.usualFilters", With("kind", NameOf(kind)), Json.UsualFilters)!;

    /// <summary>The ranges that groups by length are of.</summary>
    internal static LengthRange[] Lengths(LibraryHubKind kind) => Ask("library.lengths", With("kind", NameOf(kind)), Json.LengthRangeArray)!;

    /// <summary>The source filter in force while the library has songs from these services.</summary>
    internal static string SourceFilter(string chosen, StreamingProvider[] services) =>
        Ask("library.sourceFilter", With("chosen", chosen).Add("services", services, Json.StreamingProviderArray), Json.String)!;

    /// <summary>The genre most songs are of; null when none is known.</summary>
    internal static string? MainGenre(IEnumerable<string> genres) =>
        Ask("library.mainGenre", With("genres", genres.ToArray(), Json.StringArray), Json.String);

    /// <summary>Whether playlists can have all of these.</summary>
    internal static bool CanKeep(IEnumerable<string> paths) => Ask("media.canKeep", With("paths", paths.ToArray(), Json.StringArray), Json.Boolean);

    /// <summary>Whether Smart queue can be told to play all of these more or less.</summary>
    internal static bool CanSuggest(IEnumerable<string> paths) => Ask("media.canSuggest", With("paths", paths.ToArray(), Json.StringArray), Json.Boolean);

    /// <summary>A link to a song, album, playlist or music video on a streaming service.</summary>
    internal static bool IsServiceMusic(string path) => Ask("media.isServiceMusic", With("path", path), Json.Boolean);

    /// <summary>Where a path plays from, in the bits of <c>LibraryItemSource</c>.</summary>
    internal static int PlaceOf(string path) => Ask("media.placeOf", With("path", path), Json.Int32);
}

/// <summary>What goes back to its defaults together.</summary>
internal sealed record SettingsAreaDto(string[] Keys, bool HasLyrics, bool HasSound)
{
    /// <summary>Of a group, of a page (null for one without settings of its own), or of everything.</summary>
    internal static SettingsAreaDto? Of(string? group, string? page) =>
        Ask("settings.area", With("group", group).Add("page", page), Json.SettingsAreaDto);
}
