using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>
/// A streaming service's whole catalogue, as opposed to what the user has saved there. Each service implements it for
/// a signed-in account; <see cref="StreamingCatalog"/> picks the one to ask. A null answer is a request that failed.
/// Implementations may throw for a network or sign-in failure, which <see cref="StreamingCatalog"/> handles.
/// </summary>
internal interface IStreamingCatalog
{
    StreamingProvider Provider { get; }

    /// <summary>Names the catalogue, so answers from one country's are not kept for another's.</summary>
    string CacheKey { get; }

    /// <summary>
    /// One page of a search, starting <paramref name="offset"/> results in. <paramref name="category"/> is the kind
    /// wanted; a service may answer with the other kinds too.
    /// </summary>
    Task<StreamingSearchResults?> SearchAsync(string term, SearchCategory category, int offset, CancellationToken cancellationToken);

    /// <summary>The artist with exactly this name; null when there is none.</summary>
    Task<StreamingArtistRef?> FindArtistAsync(string name, CancellationToken cancellationToken);

    /// <summary>The artist's page, as soon as the first of its sections are known; the rest is still being read.</summary>
    Task<StreamingArtistPage?> GetArtistAsync(StreamingArtistRef artist, CancellationToken cancellationToken);

    /// <summary>The songs of each release, in the order given. A release that cannot be read is left out.</summary>
    Task<IReadOnlyList<StreamingAlbumSongs>> GetSongsAsync(IReadOnlyList<StreamingHomeItem> releases, CancellationToken cancellationToken);
}
