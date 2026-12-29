using System;
using System.Collections.Generic;
using System.Linq;
using Rise.App.Player.Services;
using Rise.Library;

namespace Rise.App.Player;

/// <summary>What a library page is grouped by. Up to Length they are the names of <see cref="LibrarySortField"/>.</summary>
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

internal static class LibraryGroups
{
    internal static LibraryGrouping Of(LibrarySortField field) => Enum.Parse<LibraryGrouping>(field.ToString());

    /// <summary>
    /// The groups in order. Grouped by what the list is sorted by they are ranges of it, so they follow it unless they
    /// are to go the other way. Otherwise text goes from A to Z and dates, counts and lengths from the lowest, or the
    /// other way round when <paramref name="descending"/>. What is not known comes last.
    /// </summary>
    internal static List<LibraryHubGroup> Build(IEnumerable<LibraryHubEntry> entries, LibraryGrouping by, LibraryHubKind kind, bool descending)
    {
        var compare = Comparer<IGrouping<string, LibraryHubEntry>>.Create((a, b) =>
        {
            var order = RankOf(a.First(), by).CompareTo(RankOf(b.First(), by));
            if (order == 0) order = StringComparer.CurrentCultureIgnoreCase.Compare(a.Key, b.Key);
            return descending ? -order : order;
        });
        return entries.GroupBy(entry => KeyOf(entry, by, kind), StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key == Unknown)
            .ThenBy(group => group, compare)
            .Select(group => new LibraryHubGroup(group.Key, group)).ToList();
    }

    /// <summary>The newest years and dates and the longest albums are more often wanted first than the oldest.</summary>
    internal static bool StartsDescending(LibraryGrouping by) => by is LibraryGrouping.TrackCount or LibraryGrouping.Year
        or LibraryGrouping.Decade or LibraryGrouping.Created or LibraryGrouping.Modified;

    private static string KeyOf(LibraryHubEntry entry, LibraryGrouping by, LibraryHubKind kind) => by switch
    {
        LibraryGrouping.Title => FirstCharacter(entry.Title),
        LibraryGrouping.Album => OrUnknown(entry.Album),
        LibraryGrouping.Artist => OrUnknown(entry.Artist),
        LibraryGrouping.Genre => OrUnknown(entry.Genre),
        LibraryGrouping.TrackCount => entry.TrackCountText,
        LibraryGrouping.Year => entry.Year == 0 ? Unknown : entry.YearText,
        LibraryGrouping.Created => DayKey(entry.Created),
        LibraryGrouping.Modified => DayKey(entry.Modified),
        LibraryGrouping.Length => entry.Duration == TimeSpan.Zero ? Unknown : LengthBand.Of(kind, entry.Duration).Text,
        LibraryGrouping.Decade => entry.Year == 0 ? Unknown : LibraryFilterMenu.DecadeText(entry.Year / 10 * 10),
        LibraryGrouping.Source => SourceKey(entry.Source),
        _ => entry.Title,
    };

    private static double RankOf(LibraryHubEntry entry, LibraryGrouping by) => by switch
    {
        LibraryGrouping.TrackCount => entry.TrackCount,
        LibraryGrouping.Year or LibraryGrouping.Decade => entry.Year,
        LibraryGrouping.Created => entry.Created.ToLocalTime().Date.Ticks,
        LibraryGrouping.Modified => entry.Modified.ToLocalTime().Date.Ticks,
        LibraryGrouping.Length => entry.Duration.TotalMinutes,
        // What is in one place comes before what is in several.
        LibraryGrouping.Source => System.Numerics.BitOperations.PopCount((uint)entry.Source) * 16 + (int)entry.Source,
        _ => 0,
    };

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

    internal static string FirstCharacter(string text) =>
        text.Length > 0 && char.IsLetter(text[0]) ? char.ToUpperInvariant(text[0]).ToString() : "#";

    private static string Unknown => Strings.Get("Hub_Group_Unknown");

    private static string OrUnknown(string text) => text.Length > 0 ? text : Unknown;

    private static string DayKey(DateTimeOffset date) => date == default ? Unknown : date.ToLocalTime().ToString("yyyy-MM-dd");
}
