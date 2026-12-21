using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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

    internal static MusicTrack FromCatalog(CatalogTrack track) => new(
        track.Title, track.Artist, track.Album, track.ArtworkUrl, track.PreviewUrl,
        TimeSpan.FromMilliseconds(track.DurationMs), track.TrackId);
}

/// <summary>
/// Pure parsing for Apple Music links and iTunes Lookup responses. No I/O, so it can be unit tested.
/// </summary>
public static class AppleMusicLinkParser
{
    public static bool IsAppleMusicUrl(string url) =>
        RiseStreaming.ParseLink(url)?.Service == StreamingLinkService.AppleMusic;

    /// <summary>
    /// Returns the iTunes lookup ID for a link. A track link (<c>?i=</c>) takes priority;
    /// otherwise the trailing numeric path segment is used, which is the album ID.
    /// </summary>
    public static bool TryGetLookupId(string url, out string lookupId)
    {
        var link = RiseStreaming.ParseLink(url);
        lookupId = link is { Service: StreamingLinkService.AppleMusic, Id: { Length: > 0 } id } ? id : string.Empty;
        return lookupId.Length > 0;
    }

    /// <summary>
    /// Reads the tracks in an iTunes Lookup response. Tracks without a title or artist are skipped,
    /// and a malformed response gives no tracks. iTunes track ids are Apple Music catalog song ids.
    /// </summary>
    public static IReadOnlyList<MusicTrack> ParseTracks(string json) =>
        Array.ConvertAll(RiseStreaming.ParseAppleMusicTracks(json), track => MusicTrack.FromCatalog(track) with
        {
            AppleMusicId = AppleMusicTrackUri.IsSongId(track.TrackId) ? track.TrackId : null
        });

    /// <summary>
    /// True when an Apple track has the same title and artist as a stream, ignoring case and surrounding spaces.
    /// </summary>
    public static bool IsSameSong(MusicTrack track, string title, string artist) =>
        track.Title.Trim().Equals(title.Trim(), StringComparison.OrdinalIgnoreCase)
        && track.Artist.Trim().Equals(artist.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Picks the track that best matches a title and artist from a list of search results.
    /// Exact matches win; otherwise normalized titles and artists are compared so YouTube suffixes do not break matching.
    /// </summary>
    public static MusicTrack? FindBestMatch(IEnumerable<MusicTrack> tracks, string title, string artist)
    {
        var wantedTitle = title.Trim();
        var wantedArtist = artist.Trim();
        MusicTrack? best = null;
        var bestScore = -1;
        foreach (var track in tracks)
        {
            var score = 0;
            if (IsSameSong(track, wantedTitle, wantedArtist)) score = 1000;
            else
            {
                var titleKey = YouTubeAlbumMatcher.Key(track.Title);
                var wantedKey = YouTubeAlbumMatcher.Key(wantedTitle);
                if (titleKey.Length == 0 || wantedKey.Length == 0) continue;
                if (titleKey == wantedKey) score += 100;
                else if (titleKey.Contains(wantedKey, StringComparison.Ordinal) || wantedKey.Contains(titleKey, StringComparison.Ordinal)) score += 40;
                else continue;

                var trackArtist = YouTubeAlbumMatcher.Key(track.Artist);
                var wantedArtistKey = YouTubeAlbumMatcher.Key(wantedArtist);
                if (trackArtist.Length == 0 || wantedArtistKey.Length == 0) score += 0;
                else if (trackArtist == wantedArtistKey) score += 80;
                else if (trackArtist.Contains(wantedArtistKey, StringComparison.Ordinal) || wantedArtistKey.Contains(trackArtist, StringComparison.Ordinal)) score += 50;
                else score -= 20;
            }
            if (score > bestScore)
            {
                bestScore = score;
                best = track;
            }
        }
        return best is not null && bestScore > 0 ? best : null;
    }

    /// <summary>
    /// Builds the YouTube search text used to find a playable version of a track.
    /// </summary>
    public static string BuildSearchQuery(MusicTrack track) => $"{track.Artist} - {track.Title}";
}
