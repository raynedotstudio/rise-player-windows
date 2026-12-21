using System;
using System.Collections.Generic;
using System.Linq;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

public enum LibrarySearchFilter
{
    All,
    Songs,
    Albums,
    Artists,
    Videos,
}

public sealed record LibrarySearchSection(LibrarySearchFilter Kind, IReadOnlyList<LibraryHubEntry> Entries);

public sealed record LibrarySearchSuggestion(string Text, LibraryHubKind Kind);

// Pure search over the library index. Results are grouped into sections, and suggestions come from the same matching.
public static class LibrarySearch
{
    private const int SuggestionLimit = 8;

    // Builds the browsable entries for each section once. Search filters these, so typing never rebuilds them.
    public static IReadOnlyDictionary<LibrarySearchFilter, IReadOnlyList<LibraryHubEntry>> BuildEntries(
        IEnumerable<IndexedMediaItem> items,
        IReadOnlySet<string> hiddenPaths)
    {
        var snapshot = items.ToList();
        return SectionKinds.ToDictionary(
            pair => pair.Section,
            pair => (IReadOnlyList<LibraryHubEntry>)LibraryHubEntries.Build(pair.Kind, snapshot, hiddenPaths).ToList());
    }

    public static IReadOnlyList<LibrarySearchSection> Search(
        IReadOnlyDictionary<LibrarySearchFilter, IReadOnlyList<LibraryHubEntry>> entries,
        string query,
        LibrarySearchFilter filter,
        LibrarySortField sortField,
        bool descending,
        IReadOnlyDictionary<string, string>? lyricsByPath = null)
    {
        var term = NormalizeForSearch(query);
        if (term.Length == 0) return Array.Empty<LibrarySearchSection>();

        var ranked = new List<(LibrarySearchSection Section, int BestScore)>();
        foreach (var (section, _) in SectionKinds)
        {
            if (!Includes(filter, section) || !entries.TryGetValue(section, out var all)) continue;
            var matches = all.Select(entry => (Entry: entry, Score: Score(entry, term, section == LibrarySearchFilter.Songs ? lyricsByPath : null)))
                .Where(match => match.Score > 0)
                .ToList();
            if (matches.Count == 0) continue;

            // On the All filter the strongest match comes first, so exact artist hits sit above loosely related tracks.
            var sorted = filter == LibrarySearchFilter.All
                ? matches.OrderByDescending(match => match.Score).Select(match => match.Entry).ToList()
                : LibraryHubEntries.Sort(matches.Select(match => match.Entry), sortField, descending).ToList();
            ranked.Add((new LibrarySearchSection(section, sorted), matches.Max(match => match.Score)));
        }

        // Stable sort keeps the fixed Songs / Albums / Artists / Videos order for equal best scores.
        return filter == LibrarySearchFilter.All
            ? ranked.OrderByDescending(item => item.BestScore).Select(item => item.Section).ToList()
            : ranked.Select(item => item.Section).ToList();
    }

    // Which sections have any match for the query, regardless of the active filter. Drives which filter tokens are enabled.
    public static IReadOnlySet<LibrarySearchFilter> AvailableFilters(
        IReadOnlyDictionary<LibrarySearchFilter, IReadOnlyList<LibraryHubEntry>> entries,
        string query,
        IReadOnlyDictionary<string, string>? lyricsByPath = null)
    {
        var term = NormalizeForSearch(query);
        // Nothing to match against yet, so every filter stays enabled.
        if (term.Length == 0) return Enum.GetValues<LibrarySearchFilter>().ToHashSet();

        var available = new HashSet<LibrarySearchFilter>();
        foreach (var (section, _) in SectionKinds)
        {
            var lyrics = section == LibrarySearchFilter.Songs ? lyricsByPath : null;
            if (entries.TryGetValue(section, out var all) && all.Any(e => Score(e, term, lyrics) > 0)) available.Add(section);
        }
        if (available.Count > 0) available.Add(LibrarySearchFilter.All);
        return available;
    }

    private static readonly (LibrarySearchFilter Section, LibraryHubKind Kind)[] SectionKinds =
    {
        (LibrarySearchFilter.Songs, LibraryHubKind.Songs),
        (LibrarySearchFilter.Albums, LibraryHubKind.Albums),
        (LibrarySearchFilter.Artists, LibraryHubKind.Artists),
        (LibrarySearchFilter.Videos, LibraryHubKind.Videos),
    };

    // Distinct titles, albums and artists that match the query (accent-insensitive), in that order, capped for the dropdown.
    public static IReadOnlyList<LibrarySearchSuggestion> Suggest(IReadOnlyList<IndexedMediaItem> visible, string query)
    {
        var term = NormalizeForSearch(query);
        if (term.Length == 0) return Array.Empty<LibrarySearchSuggestion>();

        var suggestions = new List<LibrarySearchSuggestion>(SuggestionLimit);
        var seen = new HashSet<(string Text, LibraryHubKind Kind)>();

        CollectSuggestions(visible, i => i.Title, LibraryHubKind.Songs, term, suggestions, seen);
        CollectSuggestions(visible, i => i.Album, LibraryHubKind.Albums, term, suggestions, seen);
        CollectSuggestions(visible, i => i.Artist, LibraryHubKind.Artists, term, suggestions, seen);

        return suggestions;
    }

    private static void CollectSuggestions(
        IReadOnlyList<IndexedMediaItem> visible,
        Func<IndexedMediaItem, string?> selector,
        LibraryHubKind kind,
        string term,
        List<LibrarySearchSuggestion> output,
        HashSet<(string Text, LibraryHubKind Kind)> seen)
    {
        if (output.Count >= SuggestionLimit) return;
        foreach (var item in visible)
        {
            var value = selector(item);
            if (string.IsNullOrEmpty(value) || !ContainsNormalized(value, term)) continue;
            if (!seen.Add((value, kind))) continue;
            output.Add(new LibrarySearchSuggestion(value, kind));
            if (output.Count >= SuggestionLimit) return;
        }
    }

    private static bool Includes(LibrarySearchFilter filter, LibrarySearchFilter section) =>
        filter == LibrarySearchFilter.All || filter == section;

    // Relevance score: exact/prefix/contains on metadata, then lyrics match, then fuzzy/token match (computed in native Rust).
    private static int Score(LibraryHubEntry entry, string normalizedTerm, IReadOnlyDictionary<string, string>? lyricsByPath)
    {
        string? lyrics = null;
        if (lyricsByPath is not null && entry.Paths.Count > 0)
            lyricsByPath.TryGetValue(entry.Paths[0], out lyrics);

        return RiseCoreNative.ScoreSearchEntry(entry.Title, entry.Artist, entry.Album, entry.FileName, lyrics, normalizedTerm);
    }

    internal static string NormalizeForSearch(string? text) => RiseCoreNative.NormalizeForSearch(text);

    private static bool ContainsNormalized(string? text, string normalizedTerm) =>
        RiseCoreNative.ContainsNormalized(text, normalizedTerm);
}
