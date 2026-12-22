using System;
using System.Diagnostics.CodeAnalysis;

namespace Rise.App.Player;

public enum AppleMusicLinkKind
{
    Song,
    Album,
    Playlist,
    Artist,
    Station,
    MusicVideo
}

/// <summary>
/// A parsed music.apple.com link. Catalog links carry a storefront and a numeric (or <c>pl.</c>/<c>ra.</c>) id;
/// library links (<c>/library/...</c>) carry a personal id such as <c>p.</c>, <c>l.</c> or <c>i.</c>. No I/O.
/// </summary>
public sealed record AppleMusicLink(AppleMusicLinkKind Kind, string Id, string Storefront)
{
    public const string DefaultStorefront = "us";

    /// <summary>True for items in the signed-in user's library rather than the public catalog.</summary>
    public bool IsLibrary => IsLibraryId(Id);

    /// <summary>The id the public iTunes Lookup API understands, or null when the link needs the Apple Music API.</summary>
    public string? LookupId => Kind is AppleMusicLinkKind.Song or AppleMusicLinkKind.Album or AppleMusicLinkKind.Artist && IsNumeric(Id)
        ? Id
        : null;

    /// <summary>The Apple Music API path (relative to <c>/v1/</c>) of a playlist's own details, or null for other links.</summary>
    public string? PlaylistApiPath => Kind != AppleMusicLinkKind.Playlist
        ? null
        : IsLibrary
            ? $"me/library/playlists/{Uri.EscapeDataString(Id)}"
            : $"catalog/{Storefront}/playlists/{Uri.EscapeDataString(Id)}";

    /// <summary>The Apple Music API path (relative to <c>/v1/</c>) of a radio station, or null for other links.</summary>
    public string? StationApiPath => Kind == AppleMusicLinkKind.Station
        ? $"catalog/{Storefront}/stations/{Uri.EscapeDataString(Id)}"
        : null;

    /// <summary>The Apple Music API path (relative to <c>/v1/</c>) of a music video, or null for other links.</summary>
    public string? MusicVideoApiPath => Kind == AppleMusicLinkKind.MusicVideo
        ? $"catalog/{Storefront}/music-videos/{Uri.EscapeDataString(Id)}"
        : null;

    /// <summary>
    /// The Apple Music API path (relative to <c>/v1/</c>) that lists this link's songs, or null when it has none
    /// (a radio station is an endless stream and a music video is watched, so neither is a list of songs).
    /// </summary>
    public string? TracksApiPath
    {
        get
        {
            var id = Uri.EscapeDataString(Id);
            return Kind switch
            {
                AppleMusicLinkKind.Playlist when IsLibrary => $"me/library/playlists/{id}/tracks",
                AppleMusicLinkKind.Playlist => $"catalog/{Storefront}/playlists/{id}/tracks",
                AppleMusicLinkKind.Album when IsLibrary => $"me/library/albums/{id}/tracks",
                AppleMusicLinkKind.Album => $"catalog/{Storefront}/albums/{id}/tracks",
                AppleMusicLinkKind.Song when IsLibrary => $"me/library/songs/{id}",
                AppleMusicLinkKind.Song => $"catalog/{Storefront}/songs/{id}",
                AppleMusicLinkKind.Artist => $"catalog/{Storefront}/artists/{id}/view/top-songs",
                _ => null
            };
        }
    }

    /// <summary>
    /// Reads a music.apple.com link such as <c>/us/album/name/123?i=456</c>, <c>/gb/playlist/name/pl.abc</c>,
    /// <c>/library/playlist/p.abc</c>, <c>/us/station/name/ra.123</c> or <c>/us/music-video/name/123</c>. A song inside
    /// an album (<c>?i=</c>) is a song link.
    /// </summary>
    public static bool TryParse(string? url, [NotNullWhen(true)] out AppleMusicLink? link)
    {
        link = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http")
            || !uri.Host.Equals("music.apple.com", StringComparison.OrdinalIgnoreCase))
            return false;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var index = 0;
        var storefront = DefaultStorefront;
        if (segments.Length > 0 && IsStorefront(segments[0]))
        {
            storefront = segments[0].ToLowerInvariant();
            index = 1;
        }
        if (segments.Length > index && segments[index].Equals("library", StringComparison.OrdinalIgnoreCase))
            index++;
        if (segments.Length < index + 2 || KindOf(segments[index]) is not { } kind)
            return false;

        if (kind == AppleMusicLinkKind.Album && QueryValue(uri.Query, "i") is { } songId && IsValidId(AppleMusicLinkKind.Song, songId))
        {
            link = new AppleMusicLink(AppleMusicLinkKind.Song, songId, storefront);
            return true;
        }

        var id = Uri.UnescapeDataString(segments[^1]);
        if (!IsValidId(kind, id)) return false;
        link = new AppleMusicLink(kind, id, storefront);
        return true;
    }

    /// <summary>
    /// The music.apple.com link of one song, by its catalog id (in <paramref name="storefront"/>) or library <c>i.</c> id,
    /// so a song taken from a playlist or album can be played, queued and shared on its own.
    /// </summary>
    public static string SongUrl(string songId, string storefront) => IsLibraryId(songId)
        ? $"https://music.apple.com/library/song/{Uri.EscapeDataString(songId)}"
        : $"https://music.apple.com/{storefront}/song/{Uri.EscapeDataString(songId)}";

    /// <summary>The music.apple.com link of a music video, by its catalog id in <paramref name="storefront"/>.</summary>
    public static string MusicVideoUrl(string videoId, string storefront) =>
        $"https://music.apple.com/{storefront}/music-video/{Uri.EscapeDataString(videoId)}";

    internal static bool IsLibraryId(string id) =>
        id.StartsWith("p.", StringComparison.Ordinal) ||
        id.StartsWith("l.", StringComparison.Ordinal) ||
        id.StartsWith("i.", StringComparison.Ordinal);

    private static AppleMusicLinkKind? KindOf(string segment) => segment.ToLowerInvariant() switch
    {
        "song" or "songs" => AppleMusicLinkKind.Song,
        "album" or "albums" => AppleMusicLinkKind.Album,
        "playlist" or "playlists" => AppleMusicLinkKind.Playlist,
        "artist" or "artists" => AppleMusicLinkKind.Artist,
        "station" or "stations" => AppleMusicLinkKind.Station,
        "music-video" or "music-videos" => AppleMusicLinkKind.MusicVideo,
        _ => null
    };

    private static bool IsValidId(AppleMusicLinkKind kind, string id) => kind switch
    {
        AppleMusicLinkKind.Playlist => (id.StartsWith("pl.", StringComparison.Ordinal) || id.StartsWith("p.", StringComparison.Ordinal)) && IsIdText(id),
        AppleMusicLinkKind.Station => id.StartsWith("ra.", StringComparison.Ordinal) && IsIdText(id),
        AppleMusicLinkKind.Album => IsNumeric(id) || (id.StartsWith("l.", StringComparison.Ordinal) && IsIdText(id)),
        AppleMusicLinkKind.Song => IsNumeric(id) || (id.StartsWith("i.", StringComparison.Ordinal) && IsIdText(id)),
        _ => IsNumeric(id)
    };

    private static bool IsStorefront(string segment) =>
        segment.Length == 2 && char.IsAsciiLetter(segment[0]) && char.IsAsciiLetter(segment[1]);

    internal static bool IsNumeric(string value)
    {
        if (value.Length == 0) return false;
        foreach (var c in value)
            if (!char.IsAsciiDigit(c)) return false;
        return true;
    }

    // Apple ids are letters, digits, dots, dashes and underscores (e.g. pl.pm-20e9f373919da7f9f4d2bb3d4b6e5f87).
    internal static bool IsIdText(string value)
    {
        if (value.Length is 0 or > 128) return false;
        foreach (var c in value)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')) return false;
        return true;
    }

    private static string? QueryValue(string query, string name)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator > 0 && pair.AsSpan(0, separator).Equals(name, StringComparison.Ordinal))
                return Uri.UnescapeDataString(pair[(separator + 1)..]);
        }
        return null;
    }
}

/// <summary>What an Apple Music queue path plays.</summary>
public enum AppleMusicItemKind
{
    Song,
    Station
}

/// <summary>
/// The queue path of an item Apple Music's own player plays: <c>applemusic://song/{id}</c> for a song, or
/// <c>applemusic://station/{id}</c> for a radio station, which plays songs one after another until stopped.
/// </summary>
public static class AppleMusicTrackUri
{
    private const string SongPrefix = "applemusic://song/";
    private const string StationPrefix = "applemusic://station/";

    /// <summary>The path for a song or station id.</summary>
    public static string Create(string id) =>
        IsSongId(id) ? SongPrefix + id
        : IsStationId(id) ? StationPrefix + id
        : throw new ArgumentException("Not an Apple Music song or station id.", nameof(id));

    public static bool IsAppleMusicTrack(string? path) => TryParse(path, out _, out _);

    public static bool TryParse(string? path, out AppleMusicItemKind kind, [NotNullWhen(true)] out string? id)
    {
        kind = AppleMusicItemKind.Station;
        if (TryGetStationId(path, out id)) return true;
        kind = AppleMusicItemKind.Song;
        return TryGetSongId(path, out id);
    }

    public static bool TryGetSongId(string? path, [NotNullWhen(true)] out string? songId) =>
        TryGetId(path, SongPrefix, IsSongId, out songId);

    public static bool TryGetStationId(string? path, [NotNullWhen(true)] out string? stationId) =>
        TryGetId(path, StationPrefix, IsStationId, out stationId);

    /// <summary>True for a catalog song id (digits) or a library song id (<c>i.</c>).</summary>
    public static bool IsSongId([NotNullWhen(true)] string? id) =>
        id is not null &&
        (AppleMusicLink.IsNumeric(id) || (id.StartsWith("i.", StringComparison.Ordinal) && AppleMusicLink.IsIdText(id)));

    /// <summary>True for a radio station id (<c>ra.</c>).</summary>
    public static bool IsStationId([NotNullWhen(true)] string? id) =>
        id is not null && id.StartsWith("ra.", StringComparison.Ordinal) && AppleMusicLink.IsIdText(id);

    private static bool TryGetId(string? path, string prefix, Func<string, bool> isValid, [NotNullWhen(true)] out string? id)
    {
        id = null;
        if (path is null || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var candidate = path[prefix.Length..];
        if (!isValid(candidate)) return false;
        id = candidate;
        return true;
    }
}
