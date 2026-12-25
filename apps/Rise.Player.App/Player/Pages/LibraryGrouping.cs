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
    /// The groups in order. Grouped by what the list is sorted by they are ranges of it, so they follow it; otherwise
    /// text goes from A to Z, dates and counts from the highest, and what is not known comes last.
    /// </summary>
    internal static List<LibraryHubGroup> Build(IEnumerable<LibraryHubEntry> entries, LibraryGrouping by, LibraryHubKind kind, bool followsSort)
    {
        var groups = entries.GroupBy(entry => KeyOf(entry, by, kind), StringComparer.OrdinalIgnoreCase);
        if (!followsSort)
        {
            groups = groups
                .OrderBy(group => group.Key == Unknown)
                .ThenBy(group => RankOf(group.First(), by))
                .ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase);
        }
        return groups.Select(group => new LibraryHubGroup(group.Key, group)).ToList();
    }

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
        LibraryGrouping.Source => SourceKey(entry.Source, entry.PartlyLocal),
        _ => entry.Title,
    };

    private static double RankOf(LibraryHubEntry entry, LibraryGrouping by) => by switch
    {
        LibraryGrouping.TrackCount => -entry.TrackCount,
        LibraryGrouping.Year or LibraryGrouping.Decade => -(double)entry.Year,
        LibraryGrouping.Created => -entry.Created.ToLocalTime().Date.Ticks,
        LibraryGrouping.Modified => -entry.Modified.ToLocalTime().Date.Ticks,
        LibraryGrouping.Length => entry.Duration.TotalMinutes,
        LibraryGrouping.Source => entry.PartlyLocal ? 1 : entry.Source == LibraryItemSource.Local ? 0 : 2,
        _ => 0,
    };

    /// <summary>Albums and artists can have songs both here and in the service's library.</summary>
    internal static string SourceKey(LibraryItemSource source, bool partlyLocal)
    {
        var local = Strings.Get("Hub_Source_Local.Text");
        var service = source switch
        {
            LibraryItemSource.AppleMusic => StreamingProviderNames.Of(StreamingProvider.AppleMusic),
            LibraryItemSource.Spotify => StreamingProviderNames.Of(StreamingProvider.Spotify),
            _ => null,
        };
        return service is null ? local : partlyLocal ? Strings.Format("Hub_Source_Both", local, service) : service;
    }

    internal static string FirstCharacter(string text) =>
        text.Length > 0 && char.IsLetter(text[0]) ? char.ToUpperInvariant(text[0]).ToString() : "#";

    private static string Unknown => Strings.Get("Hub_Group_Unknown");

    private static string OrUnknown(string text) => text.Length > 0 ? text : Unknown;

    private static string DayKey(DateTimeOffset date) => date == default ? Unknown : date.ToLocalTime().ToString("yyyy-MM-dd");
}
