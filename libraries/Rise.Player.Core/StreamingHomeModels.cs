using System;
using System.Collections.Generic;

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
    /// <summary>An upcoming concert: a page to open on the web, with nothing to play.</summary>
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

/// <summary>Where a streaming song or album belongs on its service: its album and its first artist, each null when unknown.</summary>
public sealed record StreamingItemOrigin(CatalogAlbum? Album, StreamingArtistRef? Artist);

public sealed record StreamingHomeSection(
    string Title,
    string? Subtitle,
    StreamingSectionLayout Layout,
    IReadOnlyList<StreamingHomeItem> Items,
    StreamingCardSize CardSize = StreamingCardSize.Medium);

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
    Unavailable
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
