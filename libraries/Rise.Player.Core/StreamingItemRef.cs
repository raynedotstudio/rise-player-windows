using System;
using System.Diagnostics.CodeAnalysis;

namespace Rise.App.Player;

/// <summary>What a <see cref="StreamingItemRef"/> points at.</summary>
public enum StreamingRefKind
{
    Song,
    Album,
    Artist
}

/// <summary>
/// A song, album or artist on a streaming service, read from the path or link an item carries: a queue path
/// (<c>applemusic://song/{id}</c>, <c>spotify:track:{id}</c>) or a music.apple.com or open.spotify.com link.
/// <see cref="Storefront"/> is the Apple Music storefront a catalog link names; null when the path names none. No I/O.
/// </summary>
public sealed record StreamingItemRef(StreamingProvider Provider, StreamingRefKind Kind, string Id, string? Storefront = null)
{
    /// <summary>True for an item in the user's own Apple Music library (<c>i.</c>, <c>l.</c>) rather than the catalog.</summary>
    public bool IsLibraryId => Provider == StreamingProvider.AppleMusic && AppleMusicLink.IsLibraryId(Id);

    /// <summary>The path that plays a song, which is also how the fused library lists it; null for an album or artist.</summary>
    public string? QueuePath => Kind != StreamingRefKind.Song ? null
        : Provider == StreamingProvider.AppleMusic ? AppleMusicTrackUri.Create(Id)
        : SpotifyTrackUri.Create(Id);

    /// <summary>Names this item among every service's items, for caching what is known about it.</summary>
    public string CacheKey => $"{Provider}:{Kind}:{Id}";

    /// <summary>
    /// Reads a queue path or a service link. Playlists, stations and anything that is not a streaming item give false.
    /// </summary>
    public static bool TryParse(string? pathOrUrl, [NotNullWhen(true)] out StreamingItemRef? reference)
    {
        reference = null;
        if (string.IsNullOrWhiteSpace(pathOrUrl)) return false;

        if (AppleMusicTrackUri.TryGetSongId(pathOrUrl, out var songId))
            reference = new StreamingItemRef(StreamingProvider.AppleMusic, StreamingRefKind.Song, songId);
        else if (SpotifyTrackUri.TryGetTrackId(pathOrUrl, out var trackId))
            reference = new StreamingItemRef(StreamingProvider.Spotify, StreamingRefKind.Song, trackId);
        else if (AppleMusicLink.TryParse(pathOrUrl, out var apple))
        {
            // A library link names no storefront, so the one the parser assumes for it is not passed on.
            if (KindOf(apple.Kind) is { } kind)
                reference = new StreamingItemRef(StreamingProvider.AppleMusic, kind, apple.Id, apple.IsLibrary ? null : apple.Storefront);
        }
        else if (SpotifyLinkParser.TryParseUrl(pathOrUrl, out var spotify) && SpotifyTrackUri.IsTrackId(spotify.Id) && KindOf(spotify.Kind) is { } kind)
            reference = new StreamingItemRef(StreamingProvider.Spotify, kind, spotify.Id);

        return reference is not null;
    }

    private static StreamingRefKind? KindOf(AppleMusicLinkKind kind) => kind switch
    {
        AppleMusicLinkKind.Song => StreamingRefKind.Song,
        AppleMusicLinkKind.Album => StreamingRefKind.Album,
        AppleMusicLinkKind.Artist => StreamingRefKind.Artist,
        _ => null
    };

    private static StreamingRefKind? KindOf(SpotifyLinkKind kind) => kind switch
    {
        SpotifyLinkKind.Track => StreamingRefKind.Song,
        SpotifyLinkKind.Album => StreamingRefKind.Album,
        SpotifyLinkKind.Artist => StreamingRefKind.Artist,
        _ => null
    };
}
