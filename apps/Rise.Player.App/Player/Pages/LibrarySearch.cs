using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Rise.Library;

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
            var sorted = LibraryHubEntries.Sort(matches.Select(match => match.Entry), sortField, descending).ToList();
            if (filter == LibrarySearchFilter.All)
                sorted = sorted.OrderByDescending(entry => Score(entry, term, section == LibrarySearchFilter.Songs ? lyricsByPath : null)).ToList();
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

        var titles = visible.Select(i => i.Title).Where(t => ContainsNormalized(t, term));
        var albums = visible.Select(i => i.Album).Where(a => ContainsNormalized(a, term));
        var artists = visible.Select(i => i.Artist).Where(a => ContainsNormalized(a, term));

        return titles.Select(t => new LibrarySearchSuggestion(t!, LibraryHubKind.Songs))
            .Concat(albums.Select(a => new LibrarySearchSuggestion(a!, LibraryHubKind.Albums)))
            .Concat(artists.Select(a => new LibrarySearchSuggestion(a!, LibraryHubKind.Artists)))
            .GroupBy(s => (s.Text, s.Kind))
            .Select(g => g.First())
            .Take(SuggestionLimit)
            .ToList();
    }

    private static bool Includes(LibrarySearchFilter filter, LibrarySearchFilter section) =>
        filter == LibrarySearchFilter.All || filter == section;

    // Relevance score: exact/prefix/contains on metadata, then lyrics match, then fuzzy/token match.
    private static int Score(LibraryHubEntry entry, string normalizedTerm, IReadOnlyDictionary<string, string>? lyricsByPath)
    {
        var score = FieldScore(entry.Title, normalizedTerm, exact: 1000, prefix: 700, contains: 300);
        score = Math.Max(score, FieldScore(entry.Artist, normalizedTerm, exact: 650, prefix: 500, contains: 200));
        score = Math.Max(score, FieldScore(entry.Album, normalizedTerm, exact: 600, prefix: 440, contains: 180));
        score = Math.Max(score, FieldScore(entry.FileName, normalizedTerm, exact: 560, prefix: 400, contains: 120));

        if (lyricsByPath is not null && entry.Paths.Count > 0 && lyricsByPath.TryGetValue(entry.Paths[0], out var lyrics))
            score = Math.Max(score, FieldScore(lyrics, normalizedTerm, exact: 400, prefix: 260, contains: 150, alreadyNormalized: true));

        if (score > 0) return score;

        // Multi-word / fuzzy fallback across combined metadata + lyrics.
        var combined = $"{NormalizeForSearch(entry.Title)} {NormalizeForSearch(entry.Artist)} {NormalizeForSearch(entry.Album)}";
        if (lyricsByPath is not null && entry.Paths.Count > 0 && lyricsByPath.TryGetValue(entry.Paths[0], out var lyricText))
            combined = $"{combined} {lyricText}";

        return FuzzyScore(combined, normalizedTerm);
    }

    private static int FieldScore(string? text, string normalizedTerm, int exact, int prefix, int contains, bool alreadyNormalized = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var value = alreadyNormalized ? text : NormalizeForSearch(text);
        if (value.Length == 0) return 0;
        if (value.Equals(normalizedTerm, StringComparison.Ordinal)) return exact;
        if (value.StartsWith(normalizedTerm, StringComparison.Ordinal))
        {
            var ratioBonus = (int)(100.0 * normalizedTerm.Length / Math.Max(normalizedTerm.Length, value.Length));
            return prefix + ratioBonus;
        }
        if (value.Contains(normalizedTerm, StringComparison.Ordinal))
        {
            var atWordStart = value.IndexOf(" " + normalizedTerm, StringComparison.Ordinal) >= 0;
            return atWordStart ? contains + 60 : contains;
        }
        return 0;
    }

    private static int FuzzyScore(string normalizedHaystack, string normalizedTerm)
    {
        var queryTokens = normalizedTerm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (queryTokens.Length == 0) return 0;

        var hayTokens = normalizedHaystack.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (hayTokens.Length == 0) return 0;

        var matchedTokens = 0;
        foreach (var q in queryTokens)
        {
            if (normalizedHaystack.Contains(q, StringComparison.Ordinal))
            {
                matchedTokens++;
                continue;
            }
            var maxDist = q.Length >= 7 ? 2 : q.Length >= 4 ? 1 : 0;
            if (maxDist == 0) continue;
            if (hayTokens.Any(h => Math.Abs(h.Length - q.Length) <= maxDist && Levenshtein(h, q, maxDist) <= maxDist))
                matchedTokens++;
        }

        if (matchedTokens == queryTokens.Length)
            return 80;
        return 0;
    }

    private static int Levenshtein(string a, string b, int maxDist)
    {
        var n = a.Length;
        var m = b.Length;
        if (Math.Abs(n - m) > maxDist) return maxDist + 1;
        var prev = new int[m + 1];
        var curr = new int[m + 1];
        for (var j = 0; j <= m; j++) prev[j] = j;
        for (var i = 1; i <= n; i++)
        {
            curr[0] = i;
            var rowMin = curr[0];
            for (var j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                if (curr[j] < rowMin) rowMin = curr[j];
            }
            if (rowMin > maxDist) return maxDist + 1;
            (prev, curr) = (curr, prev);
        }
        return prev[m];
    }

    internal static string NormalizeForSearch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var decomposed = text.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var lastWasSpace = false;
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            var mapped = ch switch
            {
                '’' or '‘' or '`' => '\'',
                '–' or '—' => '-',
                _ => char.ToLowerInvariant(ch),
            };
            if (char.IsWhiteSpace(mapped))
            {
                if (!lastWasSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
            }
            else
            {
                sb.Append(mapped);
                lastWasSpace = false;
            }
        }
        if (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        return sb.ToString();
    }

    private static bool ContainsNormalized(string? text, string normalizedTerm) =>
        !string.IsNullOrEmpty(text) && NormalizeForSearch(text).Contains(normalizedTerm, StringComparison.Ordinal);
}
