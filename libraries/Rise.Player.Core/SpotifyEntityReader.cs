using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>
/// Reads one playlist, album, artist or track object from Spotify's web player responses. Every query describes them
/// the same way, whatever it wraps them in, so all of the app's Spotify parsers read them here. No I/O.
/// </summary>
internal static class SpotifyEntityReader
{
    /// <summary>A playlist; null when it has no name. <paramref name="uri"/> is used when the object has none itself.</summary>
    internal static StreamingHomeItem? ReadPlaylist(JsonElement playlist, string? uri = null)
    {
        var owner = playlist.ReadObject("ownerV2")?.ReadObject("data")?.ReadString("name");
        var artwork = playlist.ReadObject("images")?.ReadArray("items")
            .Select(image => ReadImage(image))
            .FirstOrDefault(url => url is not null);
        return Create(
            StreamingItemKind.Playlist, "playlist", playlist, uri, playlist.ReadString("name"),
            string.IsNullOrWhiteSpace(owner) ? "Spotify" : owner, artwork,
            trackCount: playlist.ReadObject("content")?.ReadInt("totalCount") ?? 0);
    }

    /// <summary>
    /// An album, single or EP; null when it has no name. An artist's own releases do not repeat the artist, so
    /// <paramref name="artist"/> names them.
    /// </summary>
    internal static StreamingHomeItem? ReadAlbum(JsonElement album, string? uri = null, string artist = "")
    {
        var artists = SpotifyHomeParser.JoinPathfinderArtistNames(album);
        return Create(
            StreamingItemKind.Album, "album", album, uri, album.ReadString("name"),
            artists.Length > 0 ? artists : artist, ReadImage(album.ReadObject("coverArt")),
            trackCount: (album.ReadObject("tracksV2") ?? album.ReadObject("tracks"))?.ReadInt("totalCount") ?? 0,
            year: ReadYear(album.ReadObject("date")));
    }

    /// <summary>An artist; null when it has no name.</summary>
    internal static StreamingHomeItem? ReadArtist(JsonElement artist, string? uri = null) =>
        Create(
            StreamingItemKind.Artist, "artist", artist, uri, artist.ReadObject("profile")?.ReadString("name") ?? string.Empty,
            "Artist", ReadImage(artist.ReadObject("visuals")?.ReadObject("avatarImage")));

    /// <summary>A song; null when it has no name.</summary>
    internal static StreamingHomeItem? ReadTrack(JsonElement track, string? uri = null)
    {
        var album = track.ReadObject("albumOfTrack");
        var albumName = album?.ReadString("name") ?? string.Empty;
        var artists = SpotifyHomeParser.JoinPathfinderArtistNames(track);
        return Create(
            StreamingItemKind.Track, "track", track, uri, track.ReadString("name"),
            artists.Length > 0 ? artists : albumName, ReadImage(album?.ReadObject("coverArt")),
            trackCount: 1,
            durationMs: (track.ReadObject("duration") ?? track.ReadObject("trackDuration"))?.ReadInt("totalMilliseconds") ?? 0) is { } song
            ? song with { Album = albumName }
            : null;
    }

    /// <summary>False only for a song Spotify says this account cannot play, such as one not released in its country.</summary>
    internal static bool IsPlayable(JsonElement track) =>
        track.ReadObject("playability") is not { } playability ||
        !playability.TryGetProperty("playable", out var playable) ||
        playable.ValueKind != JsonValueKind.False;

    /// <summary>The widest picture of an image; null when it has none.</summary>
    internal static string? ReadImage(JsonElement? image)
    {
        string? best = null;
        var bestWidth = -1;
        foreach (var source in image?.ReadArray("sources") ?? [])
        {
            var url = source.ReadString("url");
            var width = source.ReadInt("width");
            if (string.IsNullOrWhiteSpace(url) || (best is not null && width <= bestWidth)) continue;
            best = url;
            bestWidth = width;
        }
        return best;
    }

    /// <summary>A release date's year: some queries give the whole date and others only the year.</summary>
    internal static uint ReadYear(JsonElement? date)
    {
        if (date is not { } value) return 0;
        var year = StreamingJsonHelpers.ParseReleaseYear(value.ReadString("isoString"));
        return year > 0 ? year : (uint)System.Math.Max(0, value.ReadInt("year"));
    }

    private static StreamingHomeItem? Create(
        StreamingItemKind kind, string linkKind, JsonElement element, string? uri, string title, string subtitle, string? artwork,
        int trackCount = 0, uint year = 0, int durationMs = 0)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var ownUri = element.ReadString("uri");
        var id = IdOf(string.IsNullOrWhiteSpace(ownUri) ? uri : ownUri);
        return new StreamingHomeItem(
            id,
            title,
            subtitle,
            artwork,
            id.Length > 0 ? $"https://open.spotify.com/{linkKind}/{id}" : null,
            PreviewUrl: null,
            System.TimeSpan.FromMilliseconds(System.Math.Max(0, durationMs)),
            trackCount,
            year,
            kind,
            StreamingProvider.Spotify);
    }

    // The id is a URI's last part: spotify:album:{id}.
    private static string IdOf(string? uri) =>
        string.IsNullOrWhiteSpace(uri) ? string.Empty : uri[(uri.LastIndexOf(':') + 1)..];
}
