using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>
/// A song saved in a streaming service's library, as the fused library shows it. <see cref="Path"/> is the
/// service path the player opens; <see cref="AddedMs"/> is when it was saved, in Unix epoch milliseconds.
/// </summary>
public sealed record StreamingLibrarySong(
    string Path,
    string Title,
    string Album,
    string Artist,
    string Genre,
    uint Year,
    uint TrackNumber,
    long DurationMs,
    long AddedMs,
    string? ArtworkUrl);

/// <summary>
/// One page of a streaming library: its songs, whether another page follows, and how many songs the whole library has
/// (0 when the service did not say).
/// </summary>
public sealed record StreamingLibraryPage(IReadOnlyList<StreamingLibrarySong> Songs, bool HasMore, int Total = 0);

/// <summary>Reads the pages of the songs saved in an Apple Music or Spotify library.</summary>
public static class StreamingLibraryParser
{
    private const int ArtworkSize = 600;

    /// <summary>
    /// A page of Apple Music's <c>me/library/songs</c>, requested with <c>include=catalog</c>. A library song often
    /// lacks its release date, genre and catalog id, so each is read from the matching catalog song when the library
    /// copy has none. Songs play by their catalog id when Apple has one, otherwise by their library id (an upload or
    /// a song no longer in the catalog).
    /// </summary>
    public static StreamingLibraryPage ParseAppleMusicSongs(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var songs = new List<StreamingLibrarySong>();
        foreach (var resource in root.ReadArray("data"))
        {
            if (resource.ReadObject("attributes") is not { } attributes) continue;
            var title = attributes.ReadString("name");
            var catalog = resource.ReadObject("relationships")?.ReadObject("catalog")?.ReadArray("data").FirstOrDefault();
            var catalogAttributes = catalog?.ReadObject("attributes");
            var catalogId = attributes.ReadObject("playParams")?.ReadString("catalogId");
            if (!AppleMusicTrackUri.IsSongId(catalogId)) catalogId = catalog?.ReadString("id");
            var id = AppleMusicTrackUri.IsSongId(catalogId) ? catalogId : resource.ReadString("id");
            if (string.IsNullOrWhiteSpace(title) || !AppleMusicTrackUri.IsSongId(id)) continue;

            string Read(string name) =>
                attributes.ReadString(name) is { Length: > 0 } value ? value : catalogAttributes?.ReadString(name) ?? string.Empty;

            songs.Add(new StreamingLibrarySong(
                AppleMusicTrackUri.Create(id),
                title,
                Read("albumName"),
                Read("artistName"),
                FirstGenre(attributes) is { Length: > 0 } genre ? genre : FirstGenre(catalogAttributes),
                StreamingJsonHelpers.ParseReleaseYear(Read("releaseDate")),
                (uint)Math.Max(0, attributes.ReadInt("trackNumber")),
                Math.Max(0, attributes.ReadInt("durationInMillis")),
                ParseTimeMs(attributes.ReadString("dateAdded")),
                AppleMusicHomeParser.ScaleArtworkUrl(
                    LastingCover(attributes.ReadObject("artwork")?.ReadString("url"), catalogAttributes?.ReadObject("artwork")?.ReadString("url")),
                    ArtworkSize)));
        }
        return new StreamingLibraryPage(songs, !string.IsNullOrWhiteSpace(root.ReadString("next")), Math.Max(0, root.ReadObject("meta")?.ReadInt("total") ?? 0));
    }

    // A library song can carry a link that stops working after a day, so the catalog's is better even when both are there.
    private static string? LastingCover(string? library, string? catalog) =>
        StreamingLibraryCovers.Lasts(library) || string.IsNullOrWhiteSpace(catalog) ? library : catalog;

    /// <summary>
    /// A page of Spotify's Liked Songs (the web player's <c>fetchLibraryTracks</c> query) that began at
    /// <paramref name="offset"/>. A song's artist is its main artist, so its album and artist pages group as on Spotify.
    /// </summary>
    public static StreamingLibraryPage ParseSpotifyLikedSongs(string json, int offset)
    {
        using var document = JsonDocument.Parse(json);
        var tracks = document.RootElement.ReadObject("data")?.ReadObject("me")?.ReadObject("library")?.ReadObject("tracks");
        if (tracks is not { } library) return new StreamingLibraryPage(Array.Empty<StreamingLibrarySong>(), false);

        var songs = new List<StreamingLibrarySong>();
        var count = 0;
        foreach (var entry in library.ReadArray("items"))
        {
            count++;
            var wrapper = entry.ReadObject("track");
            if (wrapper?.ReadObject("data") is not { } track) continue;
            var uri = wrapper.Value.ReadString("_uri");
            if (string.IsNullOrWhiteSpace(uri)) uri = track.ReadString("uri");
            var id = uri.StartsWith("spotify:track:", StringComparison.Ordinal) ? uri["spotify:track:".Length..] : string.Empty;
            var title = track.ReadString("name");
            if (string.IsNullOrWhiteSpace(title) || !SpotifyTrackUri.IsTrackId(id)) continue;

            var album = track.ReadObject("albumOfTrack");
            songs.Add(new StreamingLibrarySong(
                SpotifyTrackUri.Create(id),
                title,
                album?.ReadString("name") ?? string.Empty,
                FirstArtist(album) is { Length: > 0 } albumArtist ? albumArtist : FirstArtist(track),
                Genre: string.Empty,
                StreamingJsonHelpers.ParseReleaseYear(album?.ReadObject("date")?.ReadString("isoString")),
                (uint)Math.Max(0, track.ReadInt("trackNumber")),
                Math.Max(0, track.ReadObject("duration")?.ReadInt("totalMilliseconds") ?? 0),
                ParseTimeMs(entry.ReadObject("addedAt")?.ReadString("isoString")),
                SpotifyEntityReader.ReadImage(album?.ReadObject("coverArt"))));
        }
        var total = library.ReadInt("totalCount", -1);
        var hasMore = count > 0 && (total < 0 || offset + count < total);
        return new StreamingLibraryPage(songs, hasMore, Math.Max(0, total));
    }

    // Apple lists "Music" after a song's real genres, so the first named genre is the useful one.
    private static string FirstGenre(JsonElement? attributes) =>
        attributes?.ReadArray("genreNames")
            .Select(genre => genre.ValueKind == JsonValueKind.String ? genre.GetString() : null)
            .FirstOrDefault(genre => !string.IsNullOrWhiteSpace(genre)) ?? string.Empty;

    private static string FirstArtist(JsonElement? element) =>
        element?.ReadObject("artists")?.ReadArray("items")
            .Select(artist => artist.ReadObject("profile")?.ReadString("name") ?? string.Empty)
            .FirstOrDefault(name => name.Length > 0) ?? string.Empty;

    private static long ParseTimeMs(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time.ToUnixTimeMilliseconds()
            : 0;
}
