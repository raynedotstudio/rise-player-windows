using System;
using System.Collections.Generic;
using System.IO;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>
/// Decides whether an album someone names, by title and artist, is a given album. Pure and culture-independent.
/// </summary>
public static class AlbumIdentity
{
    /// <summary>
    /// True when <paramref name="title"/> and <paramref name="artist"/> name the album. Titles compare whole, without
    /// regard to case: another edition is another album here, since its songs differ. The artists only have to share
    /// one (<see cref="ShareAnArtist"/>), and when either side names none the title decides.
    /// </summary>
    public static bool IsAlbum(string albumTitle, string albumArtist, string title, string artist) =>
        !string.IsNullOrWhiteSpace(title) &&
        string.Equals(albumTitle.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase) &&
        (string.IsNullOrWhiteSpace(albumArtist) || string.IsNullOrWhiteSpace(artist) || ShareAnArtist(albumArtist, artist));

    /// <summary>
    /// True when two songs are on the same album. Files in one folder may credit different artists, as a compilation's do.
    /// </summary>
    public static bool AreOnOneAlbum(string album, string artist, string path, string otherAlbum, string otherArtist, string otherPath) =>
        IsAlbum(album, artist, otherAlbum, otherArtist) ||
        (!string.IsNullOrWhiteSpace(album) && string.Equals(album.Trim(), otherAlbum.Trim(), StringComparison.OrdinalIgnoreCase) &&
         Path.IsPathFullyQualified(path) && string.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(otherPath), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True when two artist credits have an artist in common. A song can credit several ("A, B", "A feat. B") where its
    /// album credits the main one, so one whole name in common is enough. Part of a name is not: "Eagles" is not
    /// "Eagles of Death Metal".
    /// </summary>
    public static bool ShareAnArtist(string first, string second) =>
        Ask("albums.shareAnArtist", With("first", first).Add("second", second), Json.Boolean);
}
