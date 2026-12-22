using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>Reads the web player's <c>searchDesktop</c> response. No I/O.</summary>
public static class SpotifySearchParser
{
    /// <summary>
    /// The whole response as results. Spotify's search has no music videos: what it lists as videos are podcast
    /// episodes. Songs Spotify cannot play here are left out.
    /// </summary>
    public static StreamingSearchResults ParseSearch(string json) => Read(json, StreamingSearchResults.Empty, search => new StreamingSearchResults
    {
        Songs = Entities(search, "tracksV2").Where(SpotifyEntityReader.IsPlayable).Select(track => SpotifyEntityReader.ReadTrack(track)).OfType<StreamingHomeItem>().ToArray(),
        Albums = Entities(search, "albumsV2").Select(album => SpotifyEntityReader.ReadAlbum(album)).OfType<StreamingHomeItem>().ToArray(),
        Artists = Entities(search, "artists").Select(artist => SpotifyEntityReader.ReadArtist(artist)).OfType<StreamingHomeItem>().ToArray(),
        Playlists = Entities(search, "playlists").Select(playlist => SpotifyEntityReader.ReadPlaylist(playlist)).OfType<StreamingHomeItem>().ToArray(),
    });

    /// <summary>The Spotify id of the album with this title by this artist, or null when the results have none.</summary>
    public static string? FindAlbumId(string json, string albumTitle, string artist) =>
        Find(json, "albumsV2", albumTitle, artist, album => IdFromUri(album.ReadString("uri"), "spotify:album:"));

    /// <summary>The Spotify id of the track with this title by this artist, or null when the results have none.</summary>
    public static string? FindTrackId(string json, string title, string artist) =>
        Find(json, "tracksV2", title, artist, track => SpotifyTrackUri.IdFromUri(track.ReadString("uri")));

    private static string? Find(string json, string list, string title, string artist, Func<JsonElement, string?> readId)
    {
        // Case, punctuation and spacing differ between services; letters and digits decide a match.
        var wantedTitle = SmartQueuePicker.Normalize(title);
        var wantedArtist = SmartQueuePicker.Normalize(artist);
        if (wantedTitle.Length == 0) return null;
        return Read(json, null, search => Entities(search, list)
            .Where(entity => SmartQueuePicker.Normalize(entity.ReadString("name")) == wantedTitle && IsBy(entity, wantedArtist))
            .Select(readId)
            .FirstOrDefault(id => id is not null));
    }

    private static bool IsBy(JsonElement entity, string wantedArtist)
    {
        if (wantedArtist.Length == 0) return true;
        var names = (entity.ReadObject("artists")?.ReadArray("items") ?? [])
            .Select(artist => SmartQueuePicker.Normalize(artist.ReadObject("profile")?.ReadString("name") ?? string.Empty));
        return names.Any(name => name.Length > 0 && (wantedArtist.Contains(name) || name.Contains(wantedArtist)));
    }

    // Each result is wrapped, tracks twice over. Older responses did not wrap albums.
    private static IEnumerable<JsonElement> Entities(JsonElement search, string list) =>
        (search.ReadObject(list)?.ReadArray("items") ?? [])
            .Select(item => (item.ReadObject("item") ?? item).ReadObject("data") ?? item);

    private static string? IdFromUri(string uri, string prefix) =>
        uri.StartsWith(prefix, StringComparison.Ordinal) && uri.Length > prefix.Length ? uri[prefix.Length..] : null;

    private static T Read<T>(string json, T fallback, Func<JsonElement, T> read)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ReadObject("data")?.ReadObject("searchV2") is { } search ? read(search) : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }
}
