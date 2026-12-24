using System;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// A track from a music service link. PreviewUrl is the 30-second preview, kept as a fallback when the track cannot be
/// played in full. <see cref="AppleMusicId"/> and <see cref="SpotifyId"/> are set when that service itself can play the
/// track.
/// </summary>
public sealed record MusicTrack(string Title, string Artist, string Album, string? ArtworkUrl, string? PreviewUrl, TimeSpan Duration, string? TrackId = null)
{
    /// <summary>
    /// The Apple Music id that plays this item: a song (catalog digits or a library <c>i.</c> id) or a radio station
    /// (<c>ra.</c>). Null when the track is not from Apple Music.
    /// </summary>
    public string? AppleMusicId { get; init; }

    /// <summary>The Spotify track id (22 base-62 characters) that plays this item; null when it is not from Spotify.</summary>
    public string? SpotifyId { get; init; }

    /// <summary>
    /// True for a music video: it plays as video from wherever the video can be found, and is never matched to an
    /// audio upload or sent to a service's song player.
    /// </summary>
    public bool IsVideo { get; init; }

    /// <summary>
    /// The song's own place in the user's library, when it has one: it plays from there as it is, with nothing to look
    /// up. This lets one queue hold the library's songs and a service's.
    /// </summary>
    public string? LibraryPath { get; init; }
}

/// <summary>
/// Recognises Apple Music links. No I/O.
/// </summary>
public static class AppleMusicLinkParser
{
    public static bool IsAppleMusicUrl(string url) =>
        RiseStreaming.ParseLink(url)?.Service == StreamingLinkService.AppleMusic;
}
