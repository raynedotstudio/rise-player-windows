using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Rise.App.Player;

/// <summary>
/// Decides whether an album someone names, by title and artist, is a given album. Pure and culture-independent.
/// </summary>
public static partial class AlbumIdentity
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
    public static bool ShareAnArtist(string first, string second)
    {
        var names = new HashSet<string>(Names(first), StringComparer.OrdinalIgnoreCase);
        foreach (var name in Names(second))
        {
            if (names.Contains(name)) return true;
        }
        return false;
    }

    // A band whose own name holds a separator ("Earth, Wind & Fire") splits the same way on both sides, so it still
    // matches itself.
    internal static IEnumerable<string> Names(string credit)
    {
        foreach (var name in CreditSeparator().Split(credit))
        {
            var trimmed = name.Trim();
            if (trimmed.Length > 0) yield return trimmed;
        }
    }

    [GeneratedRegex(@"[,;&/]|\s(?:feat\.?|ft\.?|featuring)\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreditSeparator();
}
