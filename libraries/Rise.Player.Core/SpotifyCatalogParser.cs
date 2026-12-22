using System;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>
/// Reads where a Spotify song or album belongs (its album and its first artist) from the web player's
/// <c>getTrack</c> and <c>getAlbum</c> responses. No I/O.
/// </summary>
public static class SpotifyCatalogParser
{
    private const string AlbumPrefix = "spotify:album:";
    private const string ArtistPrefix = "spotify:artist:";

    /// <summary>The album and first artist of a <c>getTrack</c> response; null when it names neither.</summary>
    public static StreamingItemOrigin? ParseTrackOrigin(string json) => Parse(json, "trackUnion", track =>
    {
        var albumOfTrack = track.ReadObject("albumOfTrack");
        var artist = FirstArtist(track.ReadObject("firstArtist"))
            ?? FirstArtist(track.ReadObject("artists"))
            ?? FirstArtist(albumOfTrack?.ReadObject("artists"));
        return new StreamingItemOrigin(ReadAlbum(albumOfTrack, "tracks", artist), artist);
    });

    /// <summary>The album itself and its first artist from a <c>getAlbum</c> response; null when it names neither.</summary>
    public static StreamingItemOrigin? ParseAlbumOrigin(string json) => Parse(json, "albumUnion", album =>
    {
        var artist = FirstArtist(album.ReadObject("artists"));
        return new StreamingItemOrigin(ReadAlbum(album, "tracksV2", artist), artist);
    });

    private static StreamingItemOrigin? Parse(string json, string unionName, Func<JsonElement, StreamingItemOrigin> read)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ReadObject("data")?.ReadObject(unionName) is not { } union) return null;
            var origin = read(union);
            return origin.Album is null && origin.Artist is null ? null : origin;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static CatalogAlbum? ReadAlbum(JsonElement? element, string tracksName, StreamingArtistRef? artist)
    {
        if (element is not { } album) return null;
        var id = IdFromUri(album.ReadString("uri"), AlbumPrefix);
        var title = album.ReadString("name").Trim();
        if (id is null || title.Length == 0) return null;
        return new CatalogAlbum(
            id,
            title,
            artist?.Name ?? string.Empty,
            $"https://open.spotify.com/album/{id}",
            SpotifyHomeParser.ReadBestSourceUrl(album.ReadObject("coverArt")),
            StreamingJsonHelpers.ParseReleaseYear(album.ReadObject("date")?.ReadString("isoString")),
            album.ReadObject(tracksName)?.ReadInt("totalCount") ?? 0);
    }

    private static StreamingArtistRef? FirstArtist(JsonElement? artists)
    {
        var first = artists?.ReadArray("items").FirstOrDefault() ?? default;
        var id = IdFromUri(first.ReadString("uri"), ArtistPrefix);
        var name = first.ReadObject("profile")?.ReadString("name").Trim();
        return id is null || string.IsNullOrEmpty(name) ? null : new StreamingArtistRef(StreamingProvider.Spotify, id, name);
    }

    // Albums and artists have ids of the same shape as tracks: 22 letters and digits.
    private static string? IdFromUri(string uri, string prefix) =>
        uri.StartsWith(prefix, StringComparison.Ordinal) && SpotifyTrackUri.IsTrackId(uri[prefix.Length..]) ? uri[prefix.Length..] : null;
}
