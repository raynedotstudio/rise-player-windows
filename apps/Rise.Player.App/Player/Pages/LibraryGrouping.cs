using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player;

/// <summary>What a library page is grouped by.</summary>
public enum LibraryGrouping
{
    None,
    Title,
    Album,
    Artist,
    Genre,
    TrackCount,
    Year,
    Created,
    Modified,
    Length,
    Decade,
    Source,
}

/// <summary>The groups of a library page, in words. The core decides which rows are in each.</summary>
internal static class LibraryGroups
{
    /// <summary>The groups in order, and for groups by title the letters to jump to.</summary>
    internal static (List<LibraryHubGroup> Groups, List<LibraryHubGroup>? Letters) Build(
        IReadOnlyList<LibraryHubEntry> entries, LibraryGrouping by, LibraryHubKind kind, bool descending)
    {
        if (by != LibraryGrouping.Title) return (InWords(entries, Rows(entries, by, kind, descending), by, kind), null);
        var found = LibraryPages.GroupByTitle([.. entries.Select(entry => entry.Title)], descending);
        var groups = InWords(entries, found.Groups, by, kind);
        return (groups, [.. found.Letters.Select(letter => letter.Group is { } at ? groups[at] : new LibraryHubGroup(letter.Letter, []) { IsEmpty = true })]);
    }

    private static List<LibraryHubGroup> InWords(IReadOnlyList<LibraryHubEntry> entries, RowGroup[] groups, LibraryGrouping by, LibraryHubKind kind)
    {
        var word = Words(by, kind);
        return [.. groups.Select(group => new LibraryHubGroup(word(group.Key), group.Rows.Select(row => entries[row])))];
    }

    private static RowGroup[] Rows(IReadOnlyList<LibraryHubEntry> entries, LibraryGrouping by, LibraryHubKind kind, bool descending)
    {
        return by switch
        {
            LibraryGrouping.Album => Texts(entry => entry.Album),
            LibraryGrouping.Artist => Texts(entry => entry.Artist),
            LibraryGrouping.Genre => Texts(entry => entry.Genre),
            LibraryGrouping.TrackCount => Numbers(entry => entry.TrackCount),
            LibraryGrouping.Year or LibraryGrouping.Decade => Numbers(entry => entry.Year),
            LibraryGrouping.Created => Numbers(entry => DayOf(entry.Created)),
            LibraryGrouping.Modified => Numbers(entry => DayOf(entry.Modified)),
            LibraryGrouping.Length => Numbers(entry => (long)entry.Duration.TotalMilliseconds),
            LibraryGrouping.Source => Numbers(entry => (long)entry.Source),
            _ => Texts(entry => entry.Title),
        };

        RowGroup[] Texts(Func<LibraryHubEntry, string> has) => LibraryPages.Group([.. entries.Select(has)], CoreCall.NameOf(by), kind, descending);

        RowGroup[] Numbers(Func<LibraryHubEntry, long> has) => LibraryPages.Group([.. entries.Select(has)], CoreCall.NameOf(by), kind, descending);
    }

    private static Func<JsonElement, string> Words(LibraryGrouping by, LibraryHubKind kind)
    {
        var unknown = Strings.Get("Hub_Group_Unknown");
        var lengths = by == LibraryGrouping.Length ? LibraryPages.Lengths(kind) : [];
        return key => key.ValueKind switch
        {
            JsonValueKind.String => key.GetString()!,
            JsonValueKind.Number => Word(key.GetInt64()),
            _ => unknown,
        };

        string Word(long number) => by switch
        {
            LibraryGrouping.TrackCount => LibraryHubEntry.TrackCountOf((int)number),
            LibraryGrouping.Created or LibraryGrouping.Modified => DateOnly.FromDayNumber((int)number).ToString("yyyy-MM-dd"),
            LibraryGrouping.Length => LibraryFilterMenu.LengthText(lengths[number]),
            LibraryGrouping.Decade => LibraryFilterMenu.DecadeText((uint)number),
            LibraryGrouping.Source => SourceKey((LibraryItemSource)number),
            _ => number.ToString(),
        };
    }

    // The day it is where the listener is; 0 when it is not known.
    private static long DayOf(DateTimeOffset date) => date == default ? 0 : DateOnly.FromDateTime(date.ToLocalTime().Date).DayNumber;

    /// <summary>Every place that an item is in, in words.</summary>
    internal static string SourceKey(LibraryItemSource source)
    {
        var places = new List<string>(3);
        if (source.HasFlag(LibraryItemSource.Local)) places.Add(Strings.Get("Hub_Source_Local.Text"));
        if (source.HasFlag(LibraryItemSource.AppleMusic)) places.Add(StreamingProviderNames.Of(StreamingProvider.AppleMusic));
        if (source.HasFlag(LibraryItemSource.Spotify)) places.Add(StreamingProviderNames.Of(StreamingProvider.Spotify));
        if (source.HasFlag(LibraryItemSource.Online)) places.Add(Strings.Get("SourcePill_Online.Text"));
        return places.Count < 2 ? places.FirstOrDefault() ?? ""
            : Strings.Format("Hub_Source_Both", string.Join(", ", places.SkipLast(1)), places[^1]);
    }
}
