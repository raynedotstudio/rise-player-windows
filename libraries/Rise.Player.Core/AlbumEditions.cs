using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rise.App.Player;

/// <summary>An album as a music service lists it, for "more albums by this artist".</summary>
public sealed record CatalogAlbum(string Id, string Title, string Artist, string Url, string? ArtworkUrl, uint Year, int TrackCount)
{
    public bool IsSingle { get; init; }
    public bool IsClean { get; init; }
}

/// <summary>
/// Recognises editions of one album (regular, deluxe, remastered, clean) so a list shows each album once, as its
/// fullest edition. Pure and culture-independent.
/// </summary>
public static partial class AlbumEditions
{
    /// <summary>
    /// The album's title without its edition: "Midnights (3am Edition)", "Midnights - Deluxe" and "Midnights" all give
    /// "midnights". Parts that name a different record ("Vol. 2", "Live at Wembley") are kept.
    /// </summary>
    public static string BaseTitle(string title)
    {
        var text = BracketedEdition().Replace(title, " ");
        text = DashedEdition().Replace(text, " ");
        text = Spaces().Replace(text, " ").Trim().TrimEnd('-', ':', ',', ' ');
        return text.ToLowerInvariant();
    }

    /// <summary>True when two titles are editions of the same album.</summary>
    public static bool AreSameAlbum(string first, string second) =>
        string.Equals(BaseTitle(first), BaseTitle(second), StringComparison.Ordinal);

    /// <summary>
    /// One album per base title, in the order each album first appears: the edition with the most tracks, then one
    /// named deluxe or expanded, then the explicit one. Singles are left out.
    /// </summary>
    public static IReadOnlyList<CatalogAlbum> PreferFullestEditions(IEnumerable<CatalogAlbum> albums)
    {
        var order = new List<string>();
        var best = new Dictionary<string, CatalogAlbum>(StringComparer.Ordinal);
        foreach (var album in albums)
        {
            if (album.IsSingle || string.IsNullOrWhiteSpace(album.Title)) continue;
            var key = BaseTitle(album.Title);
            if (!best.TryGetValue(key, out var current))
            {
                order.Add(key);
                best[key] = album;
            }
            else if (IsFuller(album, current))
            {
                best[key] = album;
            }
        }
        return order.Select(key => best[key]).ToArray();
    }

    private static bool IsFuller(CatalogAlbum candidate, CatalogAlbum current)
    {
        if (candidate.TrackCount != current.TrackCount) return candidate.TrackCount > current.TrackCount;
        var candidateDeluxe = NamesFullEdition(candidate.Title);
        if (candidateDeluxe != NamesFullEdition(current.Title)) return candidateDeluxe;
        return current.IsClean && !candidate.IsClean;
    }

    private static bool NamesFullEdition(string title) => FullEdition().IsMatch(title);

    private const string EditionWords =
        @"deluxe|expanded|edition|remaster(?:ed)?|anniversary|bonus|special|version|explicit|clean|complete|super|" +
        @"collector'?s|platinum|extended|reissue|legacy|sped up|slowed|tour|3am";

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*\b(?:" + EditionWords + @")\b[^\)\]]*[\)\]]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BracketedEdition();

    [GeneratedRegex(@"\s+[-–—]\s+[^-–—]*\b(?:" + EditionWords + @")\b[^-–—]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DashedEdition();

    [GeneratedRegex(@"\b(?:deluxe|expanded|complete|super|platinum|collector'?s)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FullEdition();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
