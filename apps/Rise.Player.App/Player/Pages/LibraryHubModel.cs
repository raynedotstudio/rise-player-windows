using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>Where an item can be played from. A song or album that is in several places has all of them.</summary>
[Flags]
public enum LibraryItemSource
{
    None = 0,
    /// <summary>Files on this device.</summary>
    Local = 1,
    AppleMusic = 2,
    Spotify = 4,
    /// <summary>Another online source, such as a YouTube link.</summary>
    Online = 8,
}

public sealed class LibraryHubEntry
{
    // Screen readers announce a card by this.
    public override string ToString() => Artist.Length > 0 ? $"{Title}, {Artist}" : Title;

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
    // A song's copies in the other places that have it. An album or artist has one song from each of those places.
    public IReadOnlyList<string> Elsewhere { get; init; } = Array.Empty<string>();
    public bool IsVideo { get; init; }

    // Cover of a streaming service's song or album, which has no file to read artwork from.
    public string? ArtworkUrl { get; init; }

    // Everywhere the item, or some of its songs, can be played from.
    public LibraryItemSource Source { get; init; } = LibraryItemSource.Local;

    // False when the item plays from a service without being in the user's library there: a link to the service,
    // or an album or song shown from the service's own catalogue.
    public bool InLibrary { get; init; } = true;

    public string YearText => Year == 0 ? string.Empty : Year.ToString();
    public string TrackNumberText => TrackNumber == 0 ? string.Empty : TrackNumber.ToString();
    public string TrackCountText => TrackCount == 1 ? "1 track" : $"{TrackCount} tracks";
    public string ModifiedText => FormatDate(Modified);
    public string LengthText => Duration <= TimeSpan.Zero ? "" : Duration.TotalHours >= 1 ? Duration.ToString(@"h\:mm\:ss") : Duration.ToString(@"m\:ss");
    public double RatingValue => Rating ?? 0;

    // Album card state. The album page sets these from its View menu and cover loader. Made when first asked for, as most
    // rows of a library are never seen.
    public LibraryCardState Card => field ??= new();

    // Set by the hosting page. Play starts the entry; Open navigates to its details page.
    public ICommand? PlayCommand { get; set; }
    public ICommand? OpenCommand { get; set; }
    // Only in a list the user can reorder. Its parameter is how many places to move by, -1 being up.
    public ICommand? MoveCommand { get; set; }

    private static string FormatDate(DateTimeOffset date) => date == default ? string.Empty : date.ToLocalTime().ToString("g");
}

// Builds the rows for each Hub page from the library catalog (grouping, sorting and scoping happen in the Rust core).
// A null catalog means the index could not be read, so every page shows no rows.
public static class LibraryHubEntries
{
    public static List<LibraryHubEntry> Build(RiseHubCatalog? catalog, LibraryHubKind kind,
        LibrarySortField? sort = null, bool descending = false, HubScope? scope = null) =>
        catalog is null ? new() : FromCore(catalog.Entries(kind, sort, descending, scope));

    // One row per playlist track, in playlist order. Tracks missing from the library index still get a row from their file name.
    public static List<LibraryHubEntry> FromPaths(RiseHubCatalog? catalog, IEnumerable<string> paths) =>
        catalog is null
            ? paths.Select(path => new LibraryHubEntry { Title = Path.GetFileName(path), FileName = Path.GetFileName(path), TrackCount = 1, Paths = new[] { path } }).ToList()
            : FromCore(catalog.RowsForPaths(paths));

    // Songs repeat their album, artist and genre, so the rows share one copy of each.
    private static List<LibraryHubEntry> FromCore(HubEntry[] entries)
    {
        var names = new Dictionary<string, string>();
        var rows = new List<LibraryHubEntry>(entries.Length);
        foreach (var entry in entries) rows.Add(FromCore(entry, Shared));
        return rows;

        string Shared(string name) => names.TryAdd(name, name) ? name : names[name];
    }

    public static LibraryHubEntry FromCore(HubEntry entry) => FromCore(entry, name => name);

    // A fused streaming song has no file to read a cover from, so it carries its service's cover.
    private static LibraryHubEntry FromCore(HubEntry entry, Func<string, string> shared) => new()
    {
        Title = entry.Title,
        Album = shared(entry.Album),
        Artist = shared(entry.Artist),
        Genre = shared(entry.Genre),
        Year = entry.Year,
        TrackNumber = entry.TrackNumber,
        TrackCount = entry.TrackCount,
        Created = FromUnixMs(entry.CreatedMs),
        Modified = FromUnixMs(entry.ModifiedMs),
        Duration = TimeSpan.FromMilliseconds(entry.DurationMs),
        Rating = entry.Rating,
        FileName = entry.FileName,
        Paths = entry.Paths,
        Elsewhere = entry.Elsewhere,
        IsVideo = entry.IsVideo,
        Source = SourceOf(entry, out var inLibrary),
        InLibrary = inLibrary,
        ArtworkUrl = entry.ArtworkUrl,
    };

    // Only songs a service's own player plays come from the user's library there; a link to the service was put in a
    // playlist by hand.
    private static LibraryItemSource SourceOf(HubEntry entry, out bool inLibrary)
    {
        var source = LibraryItemSource.None;
        inLibrary = true;
        foreach (var path in entry.Paths)
        {
            var origin = SourceOfPath(path);
            if (origin != LibraryItemSource.Local && (source & origin) == 0) inLibrary &= MediaSource.PlaysInService(path);
            source |= origin;
        }
        foreach (var path in entry.Elsewhere) source |= SourceOfPath(path);
        return source == LibraryItemSource.None ? LibraryItemSource.Local : source;
    }

    // Where one path plays from. A song the service's own player plays and a page on the service's site (an album
    // or playlist opened from the service) both count as that service; any other address is Online. A path that is
    // not an address is checked no further, so a file costs what it always did.
    internal static LibraryItemSource SourceOfPath(string path) =>
        MediaSource.IsAppleMusic(path) ? LibraryItemSource.AppleMusic
        : MediaSource.IsSpotify(path) ? LibraryItemSource.Spotify
        : !MediaSource.IsStream(path) ? LibraryItemSource.Local
        : AppleMusicLinkParser.IsAppleMusicUrl(path) ? LibraryItemSource.AppleMusic
        : SpotifyLinkParser.IsSpotifyUrl(path) ? LibraryItemSource.Spotify
        : LibraryItemSource.Online;

    // For an item that already names its service, such as one from the streaming home.
    internal static LibraryItemSource SourceOfProvider(StreamingProvider provider) => provider switch
    {
        StreamingProvider.Spotify => LibraryItemSource.Spotify,
        _ => LibraryItemSource.AppleMusic,
    };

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

    // An album on a streaming service, as the album page opens it: its link stands in for its songs' paths.
    public static LibraryHubEntry FromCatalogAlbum(CatalogAlbum album) => new()
    {
        Title = album.Title,
        Album = album.Title,
        Artist = album.Artist,
        Year = album.Year,
        TrackCount = album.TrackCount,
        ArtworkUrl = album.ArtworkUrl,
        Paths = new[] { album.Url },
    };
}
