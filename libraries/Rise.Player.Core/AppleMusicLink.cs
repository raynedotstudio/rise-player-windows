using System;
using System.Diagnostics.CodeAnalysis;
using static Rise.App.Player.CoreCall;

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

    /// <summary>The id the public iTunes Lookup API understands, or null when the link needs the Apple Music API.</summary>
    public string? LookupId => Kind is AppleMusicLinkKind.Song or AppleMusicLinkKind.Album or AppleMusicLinkKind.Artist && IsNumeric(Id)
        ? Id
        : null;

    /// <summary>
    /// Reads a music.apple.com link such as <c>/us/album/name/123?i=456</c>, <c>/gb/playlist/name/pl.abc</c>,
    /// <c>/library/playlist/p.abc</c>, <c>/us/station/name/ra.123</c> or <c>/us/music-video/name/123</c>. A song inside
    /// an album (<c>?i=</c>) is a song link.
    /// </summary>
    public static bool TryParse(string? url, [NotNullWhen(true)] out AppleMusicLink? link)
    {
        // Most paths asked about are files, which need no closer look.
        link = IsWebAddress(url) ? Ask("apple.parseLink", With("url", url), Json.AppleMusicLink) : null;
        return link is not null;
    }

    internal static bool IsWebAddress([NotNullWhen(true)] string? text) =>
        text is not null && text.AsSpan().TrimStart().StartsWith("http", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The music.apple.com link of one song, by its catalog id (in <paramref name="storefront"/>) or library <c>i.</c> id,
    /// so a song taken from a playlist or album can be played, queued and shared on its own.
    /// </summary>
    public static string SongUrl(string songId, string storefront) => IsLibraryId(songId)
        ? $"https://music.apple.com/library/song/{Uri.EscapeDataString(songId)}"
        : $"https://music.apple.com/{storefront}/song/{Uri.EscapeDataString(songId)}";

    internal static bool IsLibraryId(string id) =>
        id.StartsWith("p.", StringComparison.Ordinal) ||
        id.StartsWith("l.", StringComparison.Ordinal) ||
        id.StartsWith("i.", StringComparison.Ordinal);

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
