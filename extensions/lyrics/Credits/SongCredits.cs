using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rise.Lyrics;

/// <summary>The groups credits are shown in, in this order.</summary>
internal enum CreditSection
{
    Performers,
    Writers,
    Production
}

/// <summary>One person's part in a song. <paramref name="Role"/> is a string key ("Producer") or an instrument's own name.</summary>
internal sealed record CreditEntry(CreditSection Section, string Name, string Role);

/// <summary>A person or group and everything they did, within one section.</summary>
internal sealed record CreditedPerson(string Name, IReadOnlyList<string> Roles);

/// <summary>Everyone who made a song: who performs it, who wrote it, and who produced and engineered it.</summary>
internal sealed partial class SongCredits
{
    internal static SongCredits None { get; } = new([], fromMusicBrainz: false);

    private readonly IReadOnlyList<CreditEntry> entries;

    internal SongCredits(IReadOnlyList<CreditEntry> entries, bool fromMusicBrainz)
    {
        this.entries = entries;
        FromMusicBrainz = fromMusicBrainz && entries.Count > 0;
    }

    internal bool IsEmpty => entries.Count == 0;

    /// <summary>Whether MusicBrainz supplied any of them, which is then said under them.</summary>
    internal bool FromMusicBrainz { get; }

    internal bool Has(CreditSection section) => entries.Any(entry => entry.Section == section);

    /// <summary>The people of one section, each once, in the order they are credited.</summary>
    internal IReadOnlyList<CreditedPerson> In(CreditSection section)
    {
        var people = entries.Where(entry => entry.Section == section).GroupBy(entry => Key(entry.Name), StringComparer.Ordinal).ToArray();
        var keys = people.Select(person => person.Key).ToHashSet(StringComparer.Ordinal);
        return people
            .Where(person => !NamesOnly(person.First().Name, keys))
            .Select(person => new CreditedPerson(person.First().Name, person.Select(entry => entry.Role).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()))
            .ToArray();
    }

    // A file often names everyone in one go ("Clean Bandit, Sean Paul & Anne-Marie"), which says nothing new once each
    // of them is credited. "Simon & Garfunkel" stays, as neither half is credited alone.
    private static bool NamesOnly(string name, HashSet<string> credited) =>
        NameSeparators().Split(name).Where(part => part.Trim().Length > 0).Select(Key).ToArray() is { Length: > 1 } parts && parts.All(credited.Contains);

    [GeneratedRegex(@"[,;&/]|\s(?:and|with|x|feat\.?|ft\.?|featuring)\s", RegexOptions.IgnoreCase)]
    private static partial Regex NameSeparators();

    /// <summary>These credits, with the ones only <paramref name="other"/> knows added.</summary>
    internal SongCredits With(SongCredits other) => new(entries.Concat(other.entries).ToArray(), FromMusicBrainz || other.FromMusicBrainz);

    // "Anne-Marie" is written with different hyphens in different places, and names with and without their accents.
    private static string Key(string name) => string.Concat(name.Normalize(System.Text.NormalizationForm.FormD)
        .Where(c => char.IsLetterOrDigit(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
        .ToUpperInvariant() is { Length: > 0 } key ? key : name;
}
