using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// The album and artist named by the first result of an iTunes Lookup for a song or album id, which needs no
    /// sign-in. The album's link is built in <paramref name="storefront"/>, because the link a song's result carries
    /// points at the song. Null when the response names neither.
    /// </summary>
    public static StreamingItemOrigin? ParseLookupOrigin(string json, string storefront)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var result = document.RootElement.ReadArray("results").FirstOrDefault();
            var artistName = result.ReadString("artistName").Trim();

            var albumId = ReadNumericId(result, "collectionId");
            var albumTitle = result.ReadString("collectionName").Trim();
            // A compilation names its own artist apart from each song's.
            var albumArtist = result.ReadString("collectionArtistName").Trim();
            var album = albumId.Length > 0 && albumTitle.Length > 0
                ? new CatalogAlbum(
                    albumId,
                    albumTitle,
                    albumArtist.Length > 0 ? albumArtist : artistName,
                    $"https://music.apple.com/{storefront}/album/{albumId}",
                    AppleMusicHomeParser.ScaleArtworkUrl(result.ReadString("artworkUrl100"), 600),
                    StreamingJsonHelpers.ParseReleaseYear(result.ReadString("releaseDate")),
                    result.ReadInt("trackCount"))
                : null;

            var artistId = ReadNumericId(result, "artistId");
            var artist = artistId.Length > 0 && artistName.Length > 0
                ? new StreamingArtistRef(StreamingProvider.AppleMusic, artistId, artistName)
                : null;

            return album is null && artist is null ? null : new StreamingItemOrigin(album, artist);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The albums by exactly <paramref name="artistName"/> in an iTunes search's answer, every edition included and
    /// singles and EPs left out.
    /// </summary>
    public static IReadOnlyList<CatalogAlbum> ParseAlbumSearch(JsonElement search, string artistName)
    {
        var albums = new List<CatalogAlbum>();
        foreach (var item in search.ReadArray("results"))
        {
            var type = item.ReadString("collectionType");
            var artist = item.ReadString("artistName").Trim();
            var title = item.ReadString("collectionName").Trim();
            var url = item.ReadString("collectionViewUrl");
            var trackCount = item.ReadInt("trackCount");
            if (type.Length > 0 && !type.Equals("Album", StringComparison.OrdinalIgnoreCase)) continue;
            if (title.Length == 0 || url.Length == 0 || !artist.Equals(artistName.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (IsSingleOrEp(title, trackCount)) continue;

            var id = ReadNumericId(item, "collectionId");
            albums.Add(new CatalogAlbum(
                id.Length > 0 ? id : url,
                title,
                artist,
                url,
                AppleMusicHomeParser.ScaleArtworkUrl(item.ReadString("artworkUrl100"), 600),
                StreamingJsonHelpers.ParseReleaseYear(item.ReadString("releaseDate")),
                trackCount)
            {
                IsClean = item.ReadString("collectionExplicitness") == "cleaned",
            });
        }
        return albums;
    }

    // iTunes marks most of them in the title; the rest are told by how short they are.
    private static bool IsSingleOrEp(string title, int trackCount) =>
        SingleOrEpEndings.Any(ending => title.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) || trackCount is > 0 and < 5;

    private static readonly string[] SingleOrEpEndings = [" - Single", " - EP", " (Single)", " (EP)"];

    // iTunes writes ids as numbers, and they are close to outgrowing 32 bits.
    private static string ReadNumericId(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0
            ? id.ToString(CultureInfo.InvariantCulture)
            : string.Empty;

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
