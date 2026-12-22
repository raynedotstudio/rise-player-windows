using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>One page of an artist's releases, and how many there are in all.</summary>
public sealed record SpotifyReleasePage(IReadOnlyList<SpotifyRelease> Releases, int TotalCount)
{
    public static SpotifyReleasePage Empty { get; } = new([], 0);
}

public enum SpotifyReleaseType
{
    Album,
    /// <summary>A single or an EP, which Spotify lists together.</summary>
    Single,
    Compilation
}

public sealed record SpotifyRelease(StreamingHomeItem Item, SpotifyReleaseType Type);

/// <summary>Reads an artist's page from the web player's artist queries. No I/O.</summary>
public static class SpotifyArtistParser
{
    /// <summary>
    /// The artist, top songs, latest release and the first of its videos, playlists and guest appearances, from a
    /// <c>queryArtistOverview</c> response. The full discography is a query of its own (<see cref="ParseReleases"/>).
    /// Null when the response holds no artist.
    /// </summary>
    public static StreamingArtistCatalog? ParseOverview(string json, StreamingArtistRef artist) => ReadArtist(json, (StreamingArtistCatalog?)null, union =>
    {
        var discography = union.ReadObject("discography");
        var latest = discography?.ReadObject("latest");
        return new StreamingArtistCatalog(artist)
        {
            TopSongs = Items(discography?.ReadObject("topTracks"), "track")
                .Where(SpotifyEntityReader.IsPlayable)
                .Select(track => SpotifyEntityReader.ReadTrack(track))
                .OfType<StreamingHomeItem>()
                .ToArray(),
            LatestRelease = latest is { } release ? SpotifyEntityReader.ReadAlbum(release, artist: artist.Name) : null,
            Playlists = ReadPlaylists(union),
            AppearsOn = ReadAppearsOn(union),
            MusicVideos = ReadVideos(union),
        };
    });

    /// <summary>One page of a <c>queryArtistDiscographyAll</c> response, newest first as it was asked for.</summary>
    public static SpotifyReleasePage ParseReleases(string json, string artistName) => ReadArtist(json, SpotifyReleasePage.Empty, union =>
    {
        var all = union.ReadObject("discography")?.ReadObject("all");
        var releases = FirstReleases(all)
            .Select(release => (Type: TypeOf(release.ReadString("type")), Item: SpotifyEntityReader.ReadAlbum(release, artist: artistName)))
            .Where(release => release.Item is not null)
            .Select(release => new SpotifyRelease(release.Item!, release.Type))
            .ToArray();
        return new SpotifyReleasePage(releases, all?.ReadInt("totalCount") ?? 0);
    });

    /// <summary>The playlists the artist made or features on their page, from <c>queryArtistPlaylists</c>.</summary>
    public static IReadOnlyList<StreamingHomeItem> ParsePlaylists(string json) => ReadArtist(json, [], ReadPlaylists);

    /// <summary>Other artists' records the artist is on, from <c>queryArtistAppearsOn</c>.</summary>
    public static IReadOnlyList<StreamingHomeItem> ParseAppearsOn(string json) => ReadArtist(json, [], ReadAppearsOn);

    /// <summary>The artist's music videos, from <c>queryArtistRelatedVideos</c>.</summary>
    public static IReadOnlyList<StreamingHomeItem> ParseMusicVideos(string json) => ReadArtist(json, [], ReadVideos);

    private static IReadOnlyList<StreamingHomeItem> ReadPlaylists(JsonElement union) =>
        Items(union.ReadObject("profile")?.ReadObject("playlistsV2"), "data")
            .Select(playlist => SpotifyEntityReader.ReadPlaylist(playlist))
            .OfType<StreamingHomeItem>()
            .ToArray();

    private static IReadOnlyList<StreamingHomeItem> ReadAppearsOn(JsonElement union) =>
        FirstReleases(union.ReadObject("relatedContent")?.ReadObject("appearsOn"))
            .Select(release => SpotifyEntityReader.ReadAlbum(release))
            .OfType<StreamingHomeItem>()
            .ToArray();

    // Spotify lists a music video as a track. It is shown as a video here, so it plays as one.
    private static IReadOnlyList<StreamingHomeItem> ReadVideos(JsonElement union) =>
        Items(union.ReadObject("relatedMusicVideos"), "data")
            .Select(video => SpotifyEntityReader.ReadTrack(video))
            .OfType<StreamingHomeItem>()
            .Select(video => video with { Kind = StreamingItemKind.MusicVideo, Album = string.Empty })
            .DistinctBy(video => video.Id, StringComparer.Ordinal)
            .ToArray();

    // Editions of one release are listed together; the first is the one Spotify shows.
    private static IEnumerable<JsonElement> FirstReleases(JsonElement? list) =>
        (list?.ReadArray("items") ?? [])
            .Select(group => group.ReadObject("releases")?.ReadArray("items").FirstOrDefault() ?? default)
            .Where(release => release.ValueKind == JsonValueKind.Object);

    private static IEnumerable<JsonElement> Items(JsonElement? list, string name) =>
        (list?.ReadArray("items") ?? [])
            .Select(item => item.ReadObject(name))
            .OfType<JsonElement>();

    private static SpotifyReleaseType TypeOf(string type) => type switch
    {
        "SINGLE" or "EP" => SpotifyReleaseType.Single,
        "COMPILATION" => SpotifyReleaseType.Compilation,
        _ => SpotifyReleaseType.Album
    };

    private static T ReadArtist<T>(string json, T fallback, Func<JsonElement, T> read)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ReadObject("data")?.ReadObject("artistUnion") is { } union ? read(union) : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }
}
