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
    MusicVideo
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
    StreamingProvider Provider);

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

public sealed record StreamingAccountProfile(
    StreamingProvider Provider,
    bool IsSignedIn,
    string DisplayName,
    string? Subtitle = null,
    string? AvatarUrl = null)
{
    public static StreamingAccountProfile Guest(StreamingProvider provider) =>
        new(provider, IsSignedIn: false, DisplayName: "Not signed in", Subtitle: "Showing public catalog");
}

public sealed record StreamingSession(
    StreamingProvider Provider,
    string AccessToken,
    string? SecondaryToken = null,
    string? Storefront = null,
    DateTimeOffset? ExpiresAt = null)
{
    public bool IsExpired => ExpiresAt is { } expiry && expiry <= DateTimeOffset.UtcNow.AddMinutes(1);
}

public sealed record StreamingHomeFeed(
    StreamingProvider Provider,
    StreamingAccountProfile Account,
    IReadOnlyList<StreamingHomeSection> Sections,
    bool IsPersonalized,
    string? Notice = null);
