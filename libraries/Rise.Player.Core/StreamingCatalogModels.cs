using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.App.Player;

/// <summary>What a service's whole catalogue has for a search, each list in the service's own order of relevance.</summary>
public sealed record StreamingSearchResults
{
    public static StreamingSearchResults Empty { get; } = new();

    public IReadOnlyList<StreamingHomeItem> Songs { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> Albums { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> Artists { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> Videos { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> Playlists { get; init; } = [];

    /// <summary>The results of one kind; none for <see cref="SearchCategory.All"/>, which is not a kind.</summary>
    public IReadOnlyList<StreamingHomeItem> Of(SearchCategory category) => category switch
    {
        SearchCategory.Songs => Songs,
        SearchCategory.Albums => Albums,
        SearchCategory.Artists => Artists,
        SearchCategory.Videos => Videos,
        SearchCategory.Playlists => Playlists,
        _ => [],
    };

    /// <summary>
    /// What <paramref name="pages"/> of a longer search add to the <paramref name="first"/>, in order. A service's
    /// ranking can move between two requests, so the same item may be on two pages; it is listed once.
    /// </summary>
    public static IReadOnlyList<StreamingHomeItem> Further(
        IReadOnlyList<StreamingHomeItem> first, IEnumerable<StreamingSearchResults?> pages, SearchCategory category)
    {
        var known = first.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        // A page that could not be read leaves a gap; the ones after it are still worth showing.
        return pages.Where(page => page is not null).SelectMany(page => page!.Of(category)).Where(item => known.Add(item.Id)).ToArray();
    }
}

/// <summary>One page of a service's list, and the address of the next page when there is one.</summary>
public sealed record StreamingItemPage(IReadOnlyList<StreamingHomeItem> Items, string? Next)
{
    public static StreamingItemPage Empty { get; } = new([], null);
}

/// <summary>
/// Everything a service lists for an artist, section by section as the service's own artist page shows it. A section
/// the service does not have for this artist is empty.
/// </summary>
public sealed record StreamingArtistCatalog(StreamingArtistRef Artist)
{
    public StreamingHomeItem? LatestRelease { get; init; }
    public IReadOnlyList<StreamingHomeItem> TopSongs { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> Albums { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> Singles { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> LiveAlbums { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> Compilations { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> AppearsOn { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> Playlists { get; init; } = [];
    public IReadOnlyList<StreamingHomeItem> MusicVideos { get; init; } = [];

    /// <summary>Everything the artist has released, newest first. Records the artist only appears on are not among them.</summary>
    public IReadOnlyList<StreamingHomeItem> Releases =>
        Albums.Concat(Singles).Concat(LiveAlbums).Concat(Compilations)
            .DistinctBy(release => release.Id, StringComparer.Ordinal)
            .OrderByDescending(release => release.Year)
            .ToArray();
}

/// <summary>
/// An artist as a service answers: <paramref name="Start"/> is the first of every section, which one request brings,
/// and <paramref name="Whole"/> is all of it, which can take many more. The two are the same object when there was
/// nothing left to read.
/// </summary>
public sealed record StreamingArtistPage(StreamingArtistCatalog Start, Task<StreamingArtistCatalog> Whole);

/// <summary>A release and its songs, in track order.</summary>
public sealed record StreamingAlbumSongs(StreamingHomeItem Album, IReadOnlyList<StreamingHomeItem> Songs);
