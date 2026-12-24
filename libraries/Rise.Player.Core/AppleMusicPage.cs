namespace Rise.App.Player;

/// <summary>
/// What an artist's or album's public Apple Music page says that the app shows. One page answers everything, so it is
/// read once and this is kept in its place: the page is close to a megabyte, and this about a kilobyte.
/// </summary>
public sealed record AppleMusicPage
{
    /// <summary>A page that says nothing of use, or an artist or album Apple Music does not have.</summary>
    public static AppleMusicPage Empty { get; } = new();

    /// <summary>The HLS playlist of the motion artwork; the wide one when the page has several.</summary>
    public Uri? Video { get; init; }

    /// <summary>Apple's background colour for the page, as 0xRRGGBB.</summary>
    public int? Background { get; init; }

    public string? Bio { get; init; }

    public string? AlbumNotes { get; init; }

    public IReadOnlyList<string> SimilarArtists { get; init; } = [];
}
