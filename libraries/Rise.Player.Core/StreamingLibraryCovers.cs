using System;
using System.Collections.Generic;
using System.Linq;

namespace Rise.App.Player;

/// <summary>An album of the streaming library, as its songs name it.</summary>
public readonly record struct StreamingAlbumKey(string Title, string Artist)
{
    /// <summary>One text for the album, the same however its songs write it.</summary>
    public string Text => $"{Title.Trim().ToLowerInvariant()}\n{(AlbumIdentity.Names(Artist).FirstOrDefault() ?? "").ToLowerInvariant()}";
}

/// <summary>
/// Finds covers for songs whose streaming service gave none that lasts. Apple Music gives a song the user uploaded, or
/// one that has left the catalog, either no cover at all or a link that stops working after a day.
/// </summary>
public static class StreamingLibraryCovers
{
    /// <summary>True when a cover's address will still work tomorrow.</summary>
    public static bool Lasts(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var address) &&
        !address.Host.EndsWith("blobstore.apple.com", StringComparison.OrdinalIgnoreCase) &&
        !address.Query.Contains("X-Amz-", StringComparison.OrdinalIgnoreCase);

    public static StreamingAlbumKey AlbumOf(StreamingLibrarySong song) => new(song.Album, song.Artist);

    /// <summary>
    /// The songs, with every cover that is missing or will stop working replaced where a lasting one is known: from
    /// another song of the album, or from <paramref name="known"/> (by <see cref="StreamingAlbumKey.Text"/>). A song
    /// without an album name keeps what it has, since it could be from anywhere.
    /// </summary>
    public static StreamingLibrarySong[] Fill(IReadOnlyList<StreamingLibrarySong> songs, IReadOnlyDictionary<string, string> known)
    {
        var covers = CoversByAlbum(songs);
        return songs.Select(song =>
        {
            if (Lasts(song.ArtworkUrl) || string.IsNullOrWhiteSpace(song.Album)) return song;
            var album = AlbumOf(song).Text;
            return covers.TryGetValue(album, out var cover) || known.TryGetValue(album, out cover) ? song with { ArtworkUrl = cover } : song;
        }).ToArray();
    }

    /// <summary>A lasting cover for each album that has one.</summary>
    public static Dictionary<string, string> CoversByAlbum(IEnumerable<StreamingLibrarySong> songs)
    {
        var covers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var song in songs)
            if (Lasts(song.ArtworkUrl) && !string.IsNullOrWhiteSpace(song.Album)) covers.TryAdd(AlbumOf(song).Text, song.ArtworkUrl!);
        return covers;
    }

    /// <summary>One song of each album that still has no lasting cover, preferring one with a link that works for now.</summary>
    public static IReadOnlyList<StreamingLibrarySong> AlbumsWithoutCovers(IEnumerable<StreamingLibrarySong> songs) =>
        songs.Where(song => !string.IsNullOrWhiteSpace(song.Album))
            .GroupBy(song => AlbumOf(song).Text, StringComparer.Ordinal)
            .Where(album => !album.Any(song => Lasts(song.ArtworkUrl)))
            .Select(album => album.FirstOrDefault(song => !string.IsNullOrWhiteSpace(song.ArtworkUrl)) ?? album.First())
            .ToArray();

    /// <summary>
    /// The cover of the album among a search's results: the album itself, or else another edition of it by the same
    /// artist, whose cover is the same or close to it. Null when neither is there.
    /// </summary>
    public static string? CoverAmong(IReadOnlyList<StreamingHomeItem> results, StreamingAlbumKey album)
    {
        if (string.IsNullOrWhiteSpace(album.Artist)) return null;
        var found = results.FirstOrDefault(item => AlbumIdentity.IsAlbum(album.Title, album.Artist, item.Title, item.Subtitle) && Lasts(item.ArtworkUrl))
            ?? results.FirstOrDefault(item => AlbumEditions.AreSameAlbum(album.Title, item.Title) && AlbumIdentity.ShareAnArtist(album.Artist, item.Subtitle) && Lasts(item.ArtworkUrl));
        return found?.ArtworkUrl;
    }
}
