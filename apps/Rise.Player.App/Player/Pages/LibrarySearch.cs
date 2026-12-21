using System;
using System.Collections.Generic;
using System.Linq;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

public sealed record LibrarySearchSection(LibrarySearchFilter Kind, IReadOnlyList<LibraryHubEntry> Entries);

public sealed record LibrarySearchSuggestion(string Text, LibraryHubKind Kind);

// Search over the library catalog. Matching, ranking and suggestions run in the Rust core; this class maps the
// results onto the view objects built once per catalog, so typing never rebuilds rows.
public static class LibrarySearch
{
    private static readonly (LibraryHubKind Kind, LibrarySearchFilter Section)[] Sections =
    {
        (LibraryHubKind.Songs, LibrarySearchFilter.Songs),
        (LibraryHubKind.Albums, LibrarySearchFilter.Albums),
        (LibraryHubKind.Artists, LibrarySearchFilter.Artists),
        (LibraryHubKind.Videos, LibrarySearchFilter.Videos),
    };

    // The rows of each section in catalog order, which is the order search results refer to.
    public static IReadOnlyDictionary<LibraryHubKind, IReadOnlyList<LibraryHubEntry>> BuildEntries(RiseHubCatalog? catalog) =>
        Sections.ToDictionary(
            pair => pair.Kind,
            pair => (IReadOnlyList<LibraryHubEntry>)LibraryHubEntries.Build(catalog, pair.Kind));

    public static IReadOnlyList<LibrarySearchSection> Search(
        RiseHubCatalog? catalog,
        IReadOnlyDictionary<LibraryHubKind, IReadOnlyList<LibraryHubEntry>> entries,
        string query,
        LibrarySearchFilter filter,
        LibrarySortField sortField,
        bool descending)
    {
        if (catalog is null) return Array.Empty<LibrarySearchSection>();
        return catalog.Search(query, filter, sortField, descending)
            .Where(section => entries.ContainsKey(section.Kind))
            .Select(section => new LibrarySearchSection(
                SectionOf(section.Kind),
                section.Entries.Select(position => entries[section.Kind][position]).ToList()))
            .ToList();
    }

    // Which sections have any match for the query, regardless of the active filter. Drives which filter tokens are enabled.
    public static IReadOnlySet<LibrarySearchFilter> AvailableFilters(RiseHubCatalog? catalog, string query) =>
        catalog?.AvailableFilters(query) ?? new HashSet<LibrarySearchFilter>();

    // Distinct titles, albums and artists that match the query (accent-insensitive), in that order, capped for the dropdown.
    public static IReadOnlyList<LibrarySearchSuggestion> Suggest(RiseHubCatalog? catalog, string query) =>
        catalog is null
            ? Array.Empty<LibrarySearchSuggestion>()
            : catalog.Suggest(query).Select(s => new LibrarySearchSuggestion(s.Text, s.Kind)).ToList();

    private static LibrarySearchFilter SectionOf(LibraryHubKind kind) => Sections.First(pair => pair.Kind == kind).Section;
}
