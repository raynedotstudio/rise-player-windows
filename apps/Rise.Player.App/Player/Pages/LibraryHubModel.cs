using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>Where a library item's songs come from: files on this device, or a streaming service's library.</summary>
public enum LibraryItemSource
{
    Local,
    AppleMusic,
    Spotify,
    /// <summary>Another online source, such as a YouTube link.</summary>
    Online,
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

    // Cover of a streaming service's song, which has no file to read artwork from.
    public string? ArtworkUrl { get; init; }

    // Where the songs come from. An album or artist with songs on this device and in a streaming library is
    // that service's, and PartlyLocal.
    public LibraryItemSource Source { get; init; }
    public bool PartlyLocal { get; init; }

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

// Builds the rows for each Hub page from the library catalog (grouping, sorting and scoping happen in the Rust core).
// A null catalog means the index could not be read, so every page shows no rows.
public static class LibraryHubEntries
{
    public static List<LibraryHubEntry> Build(RiseHubCatalog? catalog, LibraryHubKind kind,
        LibrarySortField? sort = null, bool descending = false, HubScope? scope = null) =>
        catalog is null ? new() : catalog.Entries(kind, sort, descending, scope).Select(FromCore).ToList();

    // One row per playlist track, in playlist order. Tracks missing from the library index still get a row from their file name.
    public static List<LibraryHubEntry> FromPaths(RiseHubCatalog? catalog, IEnumerable<string> paths) =>
        catalog is null
            ? paths.Select(path => new LibraryHubEntry { Title = Path.GetFileName(path), FileName = Path.GetFileName(path), TrackCount = 1, Paths = new[] { path } }).ToList()
            : catalog.RowsForPaths(paths).Select(FromCore).ToList();

    // A fused streaming song has no file to read a cover from, so it carries its service's cover.
    public static LibraryHubEntry FromCore(HubEntry entry) => new()
    {
        Title = entry.Title,
        Album = entry.Album,
        Artist = entry.Artist,
        Genre = entry.Genre,
        Year = entry.Year,
        TrackNumber = entry.TrackNumber,
        TrackCount = entry.TrackCount,
        Created = FromUnixMs(entry.CreatedMs),
        Modified = FromUnixMs(entry.ModifiedMs),
        Duration = TimeSpan.FromMilliseconds(entry.DurationMs),
        Rating = entry.Rating,
        FileName = entry.FileName,
        Paths = entry.Paths,
        IsVideo = entry.IsVideo,
        Source = SourceOf(entry.Paths, out var partlyLocal),
        PartlyLocal = partlyLocal,
        ArtworkUrl = entry.Paths.Length > 0 && StreamingLibraryStore.TryGetArtworkUrl(entry.Paths[0], out var cover) ? cover : null,
    };

    private static LibraryItemSource SourceOf(IReadOnlyList<string> paths, out bool partlyLocal)
    {
        var source = LibraryItemSource.Local;
        var hasLocal = false;
        foreach (var path in paths)
        {
            var online = MediaSource.IsAppleMusic(path) ? LibraryItemSource.AppleMusic
                : MediaSource.IsSpotify(path) ? LibraryItemSource.Spotify
                : MediaSource.IsOnline(path) ? LibraryItemSource.Online
                : LibraryItemSource.Local;
            if (online == LibraryItemSource.Local) hasLocal = true;
            else if (source == LibraryItemSource.Local) source = online;
        }
        partlyLocal = hasLocal && source != LibraryItemSource.Local;
        return source;
    }

    private static DateTimeOffset FromUnixMs(long ms) => ms == 0 ? default : DateTimeOffset.FromUnixTimeMilliseconds(ms);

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

    public static LibraryHubEntry? FindAlbumContaining(IEnumerable<LibraryHubEntry> albums, LibraryHubEntry song) =>
        albums.FirstOrDefault(a => a.Paths.Intersect(song.Paths, StringComparer.OrdinalIgnoreCase).Any());

    public static LibraryHubEntry? FindAlbumByTitle(IEnumerable<LibraryHubEntry> albums, string title) =>
        albums.FirstOrDefault(a => string.Equals(a.Title, title, StringComparison.OrdinalIgnoreCase));
}
