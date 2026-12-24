using static Rise.App.Player.CoreCall;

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
public static class AlbumEditions
{
    /// <summary>
    /// The album's title without its edition: "Midnights (3am Edition)", "Midnights - Deluxe" and "Midnights" all give
    /// "midnights". Parts that name a different record ("Vol. 2", "Live at Wembley") are kept.
    /// </summary>
    public static string BaseTitle(string title) => Ask("albums.baseTitle", With("title", title), Json.String)!;

    /// <summary>True when two titles are editions of the same album.</summary>
    public static bool AreSameAlbum(string first, string second) =>
        Ask("albums.isSameAlbum", With("first", first).Add("second", second), Json.Boolean);

    /// <summary>
    /// One album per base title, in the order each album first appears: the edition with the most tracks, then one
    /// named deluxe or expanded, then the explicit one. Singles are left out.
    /// </summary>
    public static IReadOnlyList<CatalogAlbum> PreferFullestEditions(IEnumerable<CatalogAlbum> albums) =>
        Ask("albums.preferFullest", With("albums", albums.ToArray(), Json.CatalogAlbumArray), Json.CatalogAlbumArray)!;
}
