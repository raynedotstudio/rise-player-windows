using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Rise.Library;

namespace Rise.App.Player;

public enum LibrarySortField
{
    Title,
    Album,
    Artist,
    Genre,
    TrackCount,
    Year,
    Created,
    Modified,
    Length,
}

public sealed class LibraryHubEntry
{
    public string Title { get; init; } = string.Empty;
    public string Album { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public string Genre { get; init; } = string.Empty;
    public uint Year { get; init; }
    public uint TrackNumber { get; init; }
    public int TrackCount { get; init; }
    public DateTimeOffset Created { get; init; }
    public DateTimeOffset Modified { get; init; }
    public TimeSpan Duration { get; init; }
    public double? Rating { get; init; }
    public string FileName { get; init; } = string.Empty;
    public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();
    public bool IsVideo { get; init; }

    public string YearText => Year == 0 ? string.Empty : Year.ToString();
    public string TrackNumberText => TrackNumber == 0 ? string.Empty : TrackNumber.ToString();
    public string TrackCountText => TrackCount == 1 ? "1 track" : $"{TrackCount} tracks";
    public string CreatedText => FormatDate(Created);
    public string ModifiedText => FormatDate(Modified);
    public string LengthText => Duration.TotalHours >= 1 ? Duration.ToString(@"h\:mm\:ss") : Duration.ToString(@"m\:ss");
    public string RatingText => Rating is double stars ? $"{stars:0.#} / 5" : string.Empty;
    public double RatingValue => Rating ?? 0;

    // Album card state. The album page sets these from its View menu and cover loader.
    public LibraryCardState Card { get; } = new();

    // Set by the hosting page. Play starts the entry; Open navigates to its details page.
    public ICommand? PlayCommand { get; set; }
    public ICommand? OpenCommand { get; set; }

    private static string FormatDate(DateTimeOffset date) => date == default ? string.Empty : date.ToLocalTime().ToString("g");
}

// Builds the rows for each Hub page. Songs and videos are one row per file; albums and artists aggregate files.
public static class LibraryHubEntries
{
    public static List<LibraryHubEntry> Build(LibraryHubKind kind, IEnumerable<IndexedMediaItem> items, IReadOnlySet<string> hiddenPaths)
    {
        var visible = items.Where(i => !hiddenPaths.Contains(i.Path));
        return kind switch
        {
            LibraryHubKind.Songs => visible.Where(i => !LibraryHubRules.IsVideo(i)).Select(i => FromFile(i, MusicTitle(i))).ToList(),
            LibraryHubKind.Videos => visible.Where(LibraryHubRules.IsVideo).Select(i => FromFile(i, Path.GetFileName(i.Path))).ToList(),
            LibraryHubKind.Albums => Aggregate(Music(visible).Where(i => !string.IsNullOrWhiteSpace(i.Album)), i => i.Album!),
            LibraryHubKind.Artists => Aggregate(Music(visible).Where(i => !string.IsNullOrWhiteSpace(i.Artist)), i => i.Artist!),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
    }

    // Builds the album page rows for a physical audio CD. The album paths are the disc's track URIs.
    public static (LibraryHubEntry Album, List<LibraryHubEntry> Tracks) FromAudioCd(AudioCdDisc disc)
    {
        var tracks = disc.Tracks.Select(track => new LibraryHubEntry
        {
            Title = track.Title,
            Artist = track.Artist,
            Album = disc.Title,
            Genre = disc.Genre,
            Year = disc.Year,
            TrackNumber = (uint)track.Number,
            TrackCount = 1,
            Duration = track.Duration,
            FileName = track.Number.ToString("00"),
            Paths = new[] { track.Path },
        }).ToList();
        var album = new LibraryHubEntry
        {
            Title = disc.Title,
            Album = disc.Title,
            Artist = disc.Artist,
            Genre = disc.Genre,
            Year = disc.Year,
            TrackCount = tracks.Count,
            Duration = TimeSpan.FromTicks(tracks.Sum(track => track.Duration.Ticks)),
            Paths = tracks.SelectMany(track => track.Paths).ToArray(),
        };
        return (album, tracks);
    }

    // One row per playlist track, in playlist order. Tracks missing from the library index still get a row from their file name.
    public static List<LibraryHubEntry> FromPaths(IEnumerable<string> paths, IReadOnlyList<IndexedMediaItem> indexed)
    {
        var byPath = indexed.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return paths.Select(path => byPath.TryGetValue(path, out var item)
                ? FromFile(item, MusicTitle(item))
                : FromFile(new IndexedMediaItem(path, Path.GetFileName(path), Path.GetExtension(path), 0, default), Path.GetFileName(path)))
            .ToList();
    }

    public static LibraryHubEntry? FindAlbumContaining(IEnumerable<LibraryHubEntry> albums, LibraryHubEntry song) =>
        albums.FirstOrDefault(a => a.Paths.Intersect(song.Paths, StringComparer.OrdinalIgnoreCase).Any());

    public static LibraryHubEntry? FindAlbumByTitle(IEnumerable<LibraryHubEntry> albums, string title) =>
        albums.FirstOrDefault(a => string.Equals(a.Title, title, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<IndexedMediaItem> Music(IEnumerable<IndexedMediaItem> items) => items.Where(i => !LibraryHubRules.IsVideo(i));

    private static string MusicTitle(IndexedMediaItem item) =>
        string.IsNullOrWhiteSpace(item.Title) ? Path.GetFileName(item.Path) : item.Title!;

    private static LibraryHubEntry FromFile(IndexedMediaItem item, string title) => new()
    {
        Title = title,
        Album = item.Album ?? string.Empty,
        Artist = item.Artist ?? string.Empty,
        Genre = item.Genre ?? string.Empty,
        Year = item.Year,
        TrackNumber = item.TrackNumber,
        TrackCount = 1,
        Created = item.Created,
        Modified = item.Modified,
        Duration = item.Duration,
        Rating = item.Rating,
        FileName = Path.GetFileName(item.Path),
        Paths = new[] { item.Path },
        IsVideo = LibraryHubRules.IsVideo(item),
    };

    private static List<LibraryHubEntry> Aggregate(IEnumerable<IndexedMediaItem> items, Func<IndexedMediaItem, string> key) =>
        items.GroupBy(key, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var files = group.ToList();
                return new LibraryHubEntry
                {
                    Title = group.Key,
                    Artist = files.Select(f => f.Artist).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? string.Empty,
                    Genre = files.Select(f => f.Genre).FirstOrDefault(g => !string.IsNullOrWhiteSpace(g)) ?? string.Empty,
                    Album = files.Select(f => f.Album).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)) ?? string.Empty,
                    Year = files.Max(f => f.Year),
                    TrackCount = files.Count,
                    Created = files.Min(f => f.Created),
                    Modified = files.Max(f => f.Modified),
                    Duration = TimeSpan.FromTicks(files.Sum(f => f.Duration.Ticks)),
                    Rating = MeanRating(files),
                    Paths = files.Select(f => f.Path).ToList(),
                };
            })
            .ToList();

    // Mean of the songs that have a rating. Unrated songs are left out, so the result is null when none are rated.
    private static double? MeanRating(List<IndexedMediaItem> files)
    {
        var rated = files.Where(f => f.Rating is not null).Select(f => f.Rating!.Value).ToList();
        return rated.Count == 0 ? null : rated.Average();
    }

    public static IEnumerable<LibraryHubEntry> Sort(IEnumerable<LibraryHubEntry> entries, LibrarySortField field, bool descending)
    {
        Func<LibraryHubEntry, IComparable> key = field switch
        {
            LibrarySortField.Title => e => e.Title,
            LibrarySortField.Album => e => e.Album,
            LibrarySortField.Artist => e => e.Artist,
            LibrarySortField.Genre => e => e.Genre,
            LibrarySortField.TrackCount => e => e.TrackCount,
            LibrarySortField.Year => e => e.Year,
            LibrarySortField.Created => e => e.Created,
            LibrarySortField.Modified => e => e.Modified,
            LibrarySortField.Length => e => e.Duration,
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
        };

        var comparer = Comparer<IComparable?>.Create(CompareValues);
        return descending
            ? entries.OrderByDescending(key, comparer).ToList()
            : entries.OrderBy(key, comparer).ToList();
    }

    private static int CompareValues(IComparable? a, IComparable? b) =>
        a is string sa && b is string sb
            ? StringComparer.OrdinalIgnoreCase.Compare(sa, sb)
            : Comparer<IComparable?>.Default.Compare(a, b);
}
