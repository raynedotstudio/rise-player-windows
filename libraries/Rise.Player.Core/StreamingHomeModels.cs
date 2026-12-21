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
    Station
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
