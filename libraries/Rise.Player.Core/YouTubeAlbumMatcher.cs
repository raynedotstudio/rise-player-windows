using System;
using System.Collections.Generic;
using System.Linq;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// Matches an Apple album and track to the official YouTube Music album, so the studio upload is picked instead of a live or cover version.
/// Delegates normalization and album matching to the native Rust core (`rise_core`).
/// </summary>
public static class YouTubeAlbumMatcher
{
    private const string AlbumPrefix = "Album - ";

    /// <summary>
    /// Returns the album title without the "Album - " prefix, or null when the title is not an album.
    /// </summary>
    public static string? AlbumName(string playlistTitle) =>
        playlistTitle.StartsWith(AlbumPrefix, StringComparison.Ordinal) ? playlistTitle[AlbumPrefix.Length..] : null;

    /// <summary>
    /// True when a YouTube Music album title is the Apple album name, ignoring case, punctuation and edition suffixes such as "(Deluxe Edition)".
    /// </summary>
    public static bool IsSameAlbum(string appleAlbum, string youTubeAlbum) =>
        RiseCoreNative.IsSameAlbum(appleAlbum, youTubeAlbum);

    // Removes a trailing "(...)" edition marker, for example "Southpaw (Deluxe Edition)".
    internal static string StripEdition(string title)
    {
        var open = title.LastIndexOf('(');
        return open > 0 && title.TrimEnd().EndsWith(')') ? title[..open] : title;
    }

    /// <summary>
    /// Returns the album track whose title matches the Apple track, or null when none does.
    /// </summary>
    public static string? FindTrackId(string appleTrack, IEnumerable<(string Id, string Title)> albumTracks)
    {
        var wanted = Key(appleTrack);
        return albumTracks.Where(track => Key(track.Title) == wanted).Select(track => track.Id).FirstOrDefault();
    }

    // Lowercase letters and digits only, so "Alone Again (Naturally)" and "alone again naturally" compare equal.
    public static string Key(string text) => RiseCoreNative.AlbumMatchKey(text);
}
