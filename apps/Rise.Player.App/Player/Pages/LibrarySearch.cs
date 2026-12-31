using System;
using System.Collections.Generic;
using System.Linq;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

// Search over the library catalog. Matching and ranking run in the Rust core; this class maps the results onto the
// view objects built once per catalog, so typing never rebuilds rows.
internal static class LibrarySearch
{
    // What each category is called in the library. The library has no playlists to search.
    private static readonly (SearchCategory Category, LibraryHubKind Kind, LibrarySearchFilter Filter)[] Categories =
    {
        (SearchCategory.Songs, LibraryHubKind.Songs, LibrarySearchFilter.Songs),
        (SearchCategory.Albums, LibraryHubKind.Albums, LibrarySearchFilter.Albums),
        (SearchCategory.Artists, LibraryHubKind.Artists, LibrarySearchFilter.Artists),
        (SearchCategory.Videos, LibraryHubKind.Videos, LibrarySearchFilter.Videos),
    };

    // The rows of each category in catalog order, which is the order search results refer to.
    public static IReadOnlyDictionary<LibraryHubKind, IReadOnlyList<LibraryHubEntry>> BuildEntries(RiseHubCatalog? catalog) =>
        Categories.ToDictionary(
            category => category.Kind,
            category => (IReadOnlyList<LibraryHubEntry>)LibraryHubEntries.Build(catalog, category.Kind));

    // Every match by category, most relevant category first.
    public static IReadOnlyList<(SearchCategory Category, IReadOnlyList<LibraryHubEntry> Entries)> Search(
        RiseHubCatalog? catalog,
        IReadOnlyDictionary<LibraryHubKind, IReadOnlyList<LibraryHubEntry>> entries,
        string query,
        SearchCategory category,
        LibrarySortField sortField,
        bool descending)
    {
        if (catalog is null || FilterFor(category) is not { } filter) return [];
        return catalog.Search(query, filter, sortField, descending)
            .Where(section => entries.ContainsKey(section.Kind))
            .Select(section => (
                Categories.First(known => known.Kind == section.Kind).Category,
                (IReadOnlyList<LibraryHubEntry>)section.Entries.Select(position => entries[section.Kind][position]).ToList()))
            .ToList();
    }

    // Everything of a genre, by category.
    public static IReadOnlyList<(SearchCategory Category, IReadOnlyList<LibraryHubEntry> Entries)> OfGenre(
        RiseHubCatalog? catalog, string genre, SearchCategory category, LibrarySortField sortField, bool descending)
    {
        var scope = new HubScope(Filter: new HubFilter { Genre = genre });
        return Categories.Where(known => category == SearchCategory.All || known.Category == category)
            .Select(known => (known.Category, (IReadOnlyList<LibraryHubEntry>)LibraryHubEntries.Build(catalog, known.Kind, sortField, descending, scope)))
            .Where(section => section.Item2.Count > 0)
            .ToList();
    }

    // Which categories have any match for the query, whatever the active filter is.
    public static IEnumerable<SearchCategory> AvailableCategories(RiseHubCatalog? catalog, string query)
    {
        if (catalog is null) return [];
        var filters = catalog.AvailableFilters(query);
        return Categories.Where(category => filters.Contains(category.Filter)).Select(category => category.Category);
    }

    private static LibrarySearchFilter? FilterFor(SearchCategory category) => category switch
    {
        SearchCategory.All => LibrarySearchFilter.All,
        SearchCategory.Playlists => null,
        _ => Categories.First(known => known.Category == category).Filter,
    };
}
