using System;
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
/// Reads Spotify share links. No I/O.
/// </summary>
public static class SpotifyLinkParser
{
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
}
