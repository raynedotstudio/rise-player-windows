using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Hub;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

/// <summary>
/// What Show album and Show artist open for an item: the library's own album or artist first, or else that of the item's
/// streaming service. The core decides.
/// </summary>
internal sealed class HubLinkResolver(IContentHubHost host)
{
    /// <summary>The album of a song. Without one, the reason is given.</summary>
    internal async Task<(LibraryHubEntry? Target, LinkMiss Miss)> FindAlbumAsync(LibraryHubEntry song, CancellationToken cancellationToken)
    {
        var place = await StreamingShell.Client.AlbumPlaceAsync(host.HubCatalog, song.Paths, song.Album, song.Artist, RiseNetwork.IsOnline, cancellationToken);
        var album = place.Library is { } own ? LibraryHubEntries.FromCore(own)
            : place.Service is { } streamed ? LibraryHubEntries.FromCatalogAlbum(streamed)
            : null;
        return (album, place.Miss ?? default);
    }

    /// <summary>The artist of a song or album, or the artist a streaming artist link names.</summary>
    internal async Task<(ArtistPlace? Target, LinkMiss Miss)> FindArtistAsync(LibraryHubEntry item, CancellationToken cancellationToken)
    {
        var place = await StreamingShell.Client.ArtistPlaceAsync(host.HubCatalog, item.Paths, item.Title, item.Artist, RiseNetwork.IsOnline, cancellationToken);
        return (place.Name is null ? null : place, place.Miss ?? default);
    }
}
