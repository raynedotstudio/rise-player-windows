namespace Rise.App.Player;

/// <summary>
/// What says which Apple Music album an album shown in the app is, strongest first: the album's own Apple Music link
/// (<see cref="Album"/>), one of its Apple Music songs (<see cref="Song"/>), then its title and artist. Read from the
/// album's paths, which are its files, its songs' queue paths or its link on a service. No I/O.
/// </summary>
public sealed record AppleMusicAlbumQuery(string Title, string Artist, AppleMusicLink? Album, StreamingItemRef? Song)
{
    /// <summary>
    /// Names the album asked about, for caching what is found. An album known by name is the same album in any
    /// edition, so compare these keys without regard to case.
    /// </summary>
    public string CacheKey => Album is not null ? $"album:{Album.Id}"
        : Song is not null ? $"song:{Song.Id}"
        : $"{Artist.Trim()}\n{AlbumEditions.BaseTitle(Title)}";

    /// <summary>
    /// The query for an album with these <paramref name="paths"/>; null for a Spotify album, which is Spotify's to
    /// describe. An album of files alone is asked for by name.
    /// </summary>
    public static AppleMusicAlbumQuery? For(string title, string artist, IReadOnlyList<string> paths)
    {
        AppleMusicLink? album = null;
        StreamingItemRef? song = null;
        foreach (var path in paths)
        {
            if (!StreamingItemRef.TryParse(path, out var item)) continue;
            if (item.Provider == StreamingProvider.Spotify) return null;
            // An album opened from Apple Music has its link as its only path; a song names its own album exactly.
            if (item.Kind == StreamingRefKind.Album && album is null && AppleMusicLink.TryParse(path, out var link)) album = link;
            else if (item.Kind == StreamingRefKind.Song) song ??= item;
        }
        return new AppleMusicAlbumQuery(title, artist, album, album is null ? song : null);
    }
}
