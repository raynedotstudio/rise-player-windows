using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Hub;
using Rise.Library;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>
/// The artist page to open: always by name, and with the streaming service's own artist when the item came from
/// one, since a name alone can belong to several artists.
/// </summary>
internal sealed record ArtistLink(string Name, StreamingArtistRef? Service);

/// <summary>Why Show album or Show artist has nothing to open.</summary>
internal enum HubLinkMiss
{
    /// <summary>The library has none of that name, and the item is not a streaming service's, so nowhere else has one.</summary>
    NotInLibrary,

    /// <summary>The item's streaming service did not say: offline, signed out of it, or too slow to answer.</summary>
    NoServiceAnswer,
}

/// <summary>Where a link leads. Without a <paramref name="Target"/>, <paramref name="Miss"/> says why.</summary>
internal readonly record struct HubLink<T>(T? Target, HubLinkMiss Miss = default) where T : class;

/// <summary>
/// Decides what Show album and Show artist open for an item. The library comes first: its album when it holds the
/// song or an album of that name, its artist when it has one of that name. Otherwise the item's streaming service is
/// asked for the album or artist, by the item's own id.
/// </summary>
internal sealed class HubLinkResolver(IContentHubHost host)
{
    // How long opening a page waits for a service's answer before going by the names the item carries.
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(6);

    /// <summary>The library album of a song, or its album on its streaming service.</summary>
    internal async Task<HubLink<LibraryHubEntry>> FindAlbumAsync(LibraryHubEntry song, CancellationToken cancellationToken)
    {
        StreamingItemRef.TryParse(song.Paths.FirstOrDefault(), out var reference);
        var albums = LibraryHubEntries.Build(host.HubCatalog, LibraryHubKind.Albums);

        // The fused library lists a service's song by its queue path, whichever link the item carries.
        var paths = reference?.QueuePath is { } queuePath ? song.Paths.Append(queuePath) : song.Paths;
        if ((LibraryHubEntries.FindAlbumContaining(albums, paths) ?? LibraryHubEntries.FindAlbum(albums, song.Album, song.Artist)) is { } inLibrary)
            return new(inLibrary);

        // Only a streaming service's song has an album to look for beyond the library.
        if (reference is not { Kind: StreamingRefKind.Song }) return new(null, HubLinkMiss.NotInLibrary);
        if (await FindOriginAsync(reference, cancellationToken) is not { Album: { } album }) return new(null, HubLinkMiss.NoServiceAnswer);
        // The service names the album exactly, which a song row or card may not have.
        return new(LibraryHubEntries.FindAlbum(albums, album.Title, album.Artist) ?? LibraryHubEntries.FromCatalogAlbum(album));
    }

    /// <summary>
    /// The artist of a song or album, or the artist a streaming artist link names. There is none when the item names
    /// no artist and its service cannot say.
    /// </summary>
    internal async Task<HubLink<ArtistLink>> FindArtistAsync(LibraryHubEntry item, CancellationToken cancellationToken)
    {
        StreamingItemRef.TryParse(item.Paths.FirstOrDefault(), out var reference);
        if (reference is { Kind: StreamingRefKind.Artist })
            return new(new ArtistLink(item.Title, new StreamingArtistRef(reference.Provider, reference.Id, item.Title)));

        var name = LeadArtist(item);
        var byName = string.IsNullOrWhiteSpace(name) ? null : new ArtistLink(name, Service: null);
        if (reference is null || (byName is not null && IsLibraryArtist(byName.Name))) return new(byName, HubLinkMiss.NotInLibrary);

        // A streaming item can list several artists as one name; its service knows the main one, by id.
        return await FindOriginAsync(reference, cancellationToken) is { Artist: { } artist }
            ? new(new ArtistLink(artist.Name, artist))
            : new(byName, HubLinkMiss.NoServiceAnswer);
    }

    // Artist pages are for one artist, so a song by several opens the first one credited.
    private string LeadArtist(LibraryHubEntry item)
    {
        if (item.Paths.Count == 0) return item.Artist;
        var artists = LibraryHubEntries.Build(host.HubCatalog, LibraryHubKind.Artists, scope: new HubScope(Paths: item.Paths.ToArray()));
        return artists.FirstOrDefault(a => string.Equals(a.Title, item.Artist, StringComparison.OrdinalIgnoreCase))?.Title
            ?? artists.FirstOrDefault()?.Title
            ?? item.Artist;
    }

    private bool IsLibraryArtist(string name) =>
        LibraryHubEntries.Build(host.HubCatalog, LibraryHubKind.Songs, scope: new HubScope(Artist: name)).Count > 0;

    // A slow lookup gives null, like a failed one, and the lookup itself carries on for the next request.
    private static async Task<StreamingItemOrigin?> FindOriginAsync(StreamingItemRef reference, CancellationToken cancellationToken)
    {
        try
        {
            return await StreamingOriginLookup.FindAsync(reference, cancellationToken).WaitAsync(LookupTimeout);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }
}
