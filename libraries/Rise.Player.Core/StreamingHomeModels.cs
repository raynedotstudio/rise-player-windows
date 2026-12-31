using System;
using System.Collections.Generic;
using Rise.Library.Native;

namespace Rise.App.Player;

public enum StreamingProvider
{
    AppleMusic,
    Spotify
}

public enum StreamingItemKind
{
    Album,
    Playlist,
    Artist,
    Track,
    /// <summary>A radio station: plays songs chosen by the service, one after another, until stopped.</summary>
    Station,
    /// <summary>A music video: one item that is watched, never part of a song list.</summary>
    MusicVideo,
    /// <summary>An upcoming concert: it has a page of its own, with nothing to play.</summary>
    Concert
}

public enum StreamingSectionLayout
{
    Grid,
    HorizontalCards,
    TrackList
}

public enum StreamingCardSize
{
    Small,
    Medium,
    Large
}

public sealed record StreamingHomeItem(
    string Id,
    string Title,
    string Subtitle,
    string? ArtworkUrl,
    string? ExternalUrl,
    string? PreviewUrl,
    TimeSpan Duration,
    int TrackCount,
    uint Year,
    StreamingItemKind Kind,
    StreamingProvider Provider)
{
    /// <summary>The album a song is on, when its service named it; empty for anything else.</summary>
    public string Album { get; init; } = string.Empty;

    /// <summary>
    /// The path that plays a song in its service's own player, which is also how the fused library lists it; null for
    /// anything else.
    /// </summary>
    public string? QueuePath => Kind != StreamingItemKind.Track ? null
        : Provider == StreamingProvider.Spotify
            ? SpotifyTrackUri.IsTrackId(Id) ? SpotifyTrackUri.Create(Id) : null
            : AppleMusicTrackUri.IsSongId(Id) ? AppleMusicTrackUri.Create(Id) : null;

    /// <summary>
    /// A song or music video as the item that plays it. A video carries its id only as a label: it is not a song a
    /// service's player can be handed.
    /// </summary>
    public MusicTrack ToTrack()
    {
        var track = new MusicTrack(Title, Subtitle, Album, ArtworkUrl, PreviewUrl, Duration, Id);
        if (Kind == StreamingItemKind.MusicVideo) return track with { IsVideo = true };
        if (QueuePath is null) return track;
        return Provider == StreamingProvider.Spotify ? track with { SpotifyId = Id } : track with { AppleMusicId = Id };
    }
}

/// <summary>What a playlist page shows about a streaming service's playlist besides its songs.</summary>
public sealed record StreamingPlaylistDetails(string Name, string Curator, string Description, string? ArtworkUrl);

/// <summary>An artist on a streaming service: the id the service knows the artist by, and the artist's name there.</summary>
public sealed record StreamingArtistRef(StreamingProvider Provider, string Id, string Name);

/// <summary>Why Show album or Show artist has nothing to open.</summary>
public enum LinkMiss
{
    /// <summary>The library has none of that name, and the item is not a streaming service's, so nowhere else has one.</summary>
    NotInLibrary,

    /// <summary>The item's streaming service did not say: offline, signed out of it, or too slow to answer.</summary>
    NoServiceAnswer,
}

/// <summary>Other albums by the artist of one.</summary>
/// <param name="Service">Those that are not in the library, the newest first. Only for who is signed in to a service.</param>
internal sealed record MoreAlbums(HubEntry[] Library, CatalogAlbum[] Service, bool IsSignedIn);

/// <summary>The album page to open: the library's, or else the service's. Without either, <paramref name="Miss"/> says why.</summary>
internal sealed record AlbumPlace(HubEntry? Library, CatalogAlbum? Service, LinkMiss? Miss);

/// <summary>
/// The artist page to open: always by name, and with the service's own artist when the item came from one, since a name
/// alone can belong to several artists.
/// </summary>
internal sealed record ArtistPlace(string? Name, StreamingArtistRef? Service, LinkMiss? Miss);

/// <summary>Whose link is shared.</summary>
internal enum ShareLinkService
{
    AppleMusic,
    Spotify,
    YouTubeMusic,
    Deezer,
}

/// <summary>Where a streaming song or album belongs on its service: its album and its first artist, each null when unknown.</summary>
public sealed record StreamingItemOrigin(CatalogAlbum? Album, StreamingArtistRef? Artist);

public sealed record StreamingHomeSection(
    string Title,
    string? Subtitle,
    StreamingSectionLayout Layout,
    IReadOnlyList<StreamingHomeItem> Items,
    StreamingCardSize CardSize = StreamingCardSize.Medium);

/// <summary>What Apple Music says about a concert.</summary>
/// <param name="Date">The day at the venue, as Apple writes it.</param>
/// <param name="StartsAt">In UTC, as Apple writes it: <c>2027-05-21T18:00:00Z</c>. The end is written the same way.</param>
/// <param name="Name">Of the event, for a calendar.</param>
/// <param name="Tickets">Who sells tickets, in Apple's order.</param>
/// <param name="Credit">Whom the dates come from, to be named on the page.</param>
/// <param name="Upcoming">Other concerts of the artist.</param>
public sealed record ConcertDetails(
    string Artist,
    string? ArtistId,
    string? ArtworkUrl,
    string Date,
    string Time,
    string? StartsAt,
    string? EndsAt,
    string Name,
    string Venue,
    string City,
    string Address,
    string? MapUrl,
    IReadOnlyList<TicketShop> Tickets,
    string? StationUrl,
    string Credit,
    IReadOnlyList<UpcomingConcert> Upcoming);

/// <param name="Name">Empty when Apple names no shop.</param>
public sealed record TicketShop(string Name, string Url);

/// <summary>A concert near a place.</summary>
/// <param name="Artist">Empty in a list of one artist's.</param>
/// <param name="StartsAt">As <see cref="ConcertDetails.StartsAt"/>.</param>
/// <param name="TimeZone">The venue's, as <c>Europe/London</c>.</param>
public sealed record LocalConcert(string Id, string Url, string Artist, string? ArtworkUrl, string City, string Venue, string? StartsAt, string? TimeZone);

public sealed record ConcertShelf(string Title, IReadOnlyList<LocalConcert> Concerts);

/// <param name="Details">The venue, day and time.</param>
/// <param name="StartsAt">As <see cref="ConcertDetails.StartsAt"/>.</param>
/// <param name="TimeZone">The venue's, as <c>Europe/London</c>.</param>
public sealed record UpcomingConcert(string Id, string Url, string City, string Details, string? StartsAt, string? TimeZone);

/// <summary>Who is signed in to a service.</summary>
/// <param name="Handle">The name others find them by.</param>
public sealed record StreamingAccountProfile(string Name, string? Handle = null, string? AvatarUrl = null);

public sealed record StreamingSession(
    StreamingProvider Provider,
    string AccessToken,
    string? SecondaryToken = null,
    string? Storefront = null,
    DateTimeOffset? ExpiresAt = null)
{
}

/// <summary>What a page says above its shelves.</summary>
public enum StreamingNotice
{
    SignIn,
    SessionExpired,
    /// <summary>The service has nothing for this listener yet, so the page shows what everyone sees.</summary>
    NothingPersonal,
    LibraryEmpty,
    Unavailable,
    /// <summary>The page of both services lacks the part of the feed's provider, which could not be read.</summary>
    PartMissing
}

/// <summary>Names for shelves that a service does not name.</summary>
public sealed record StreamingHomeTitles(string Featured, string LiveRadio, string RadioEpisodes, string YourStation);

public sealed record StreamingHomeFeed(
    StreamingProvider Provider,
    IReadOnlyList<StreamingHomeSection> Sections,
    bool IsPersonalized,
    StreamingNotice? Notice = null)
{
    /// <summary>What the whole of Spotify's Home can be narrowed to; empty for anything else.</summary>
    public IReadOnlyList<StreamingChip> Chips { get; init; } = [];
}
