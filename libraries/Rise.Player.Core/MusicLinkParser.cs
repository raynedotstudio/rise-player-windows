using System;
using System.Collections.Generic;
using System.Text.Json;
using Rise.Library.Native;

namespace Rise.App.Player;

public enum SpotifyLinkKind
{
    Track,
    Album,
    Artist,
    Playlist
}

public readonly record struct SpotifyLink(SpotifyLinkKind Kind, string Id);

/// <summary>
/// Pure parsing for Spotify share links and the JSON embedded in Spotify embed pages.
/// No network access, so every rule can be unit tested.
/// </summary>
public static class SpotifyLinkParser
{
    private const string EmbedPrefix = "https://open.spotify.com/embed/";

    public static bool IsSpotifyUrl(string url) => TryParseUrl(url, out _);

    public static bool TryParseUrl(string url, out SpotifyLink link)
    {
        link = default;
        if (RiseStreaming.ParseLink(url) is not { Service: StreamingLinkService.Spotify, Id: { Length: > 0 } id, SpotifyKind: { } kind }
            || !Enum.TryParse<SpotifyLinkKind>(kind, ignoreCase: true, out var parsedKind))
            return false;
        link = new SpotifyLink(parsedKind, id);
        return true;
    }

    public static string EmbedUrl(SpotifyLink link) =>
        $"{EmbedPrefix}{link.Kind.ToString().ToLowerInvariant()}/{link.Id}";

    /// <summary>
    /// Reads the track list carried by a Spotify embed page. Returns an empty list when the page has no readable data.
    /// </summary>
    public static IReadOnlyList<MusicTrack> ParseEmbedHtml(string html) =>
        Array.ConvertAll(RiseStreaming.ParseSpotifyEmbed(html), MusicTrack.FromCatalog);

    /// <summary>Reads the tracks in an embed page's <c>__NEXT_DATA__</c> JSON. Empty when it is unreadable.</summary>
    public static IReadOnlyList<MusicTrack> ParseEntityJson(string json) =>
        Array.ConvertAll(RiseStreaming.ParseSpotifyEntity(json), MusicTrack.FromCatalog);
}
