using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// The whole catalogue of the streaming service the user is signed in to, for search, artist and album pages. There is
/// none while streaming is off, nobody is signed in or the PC is offline. A request that fails gives nothing and is
/// logged: the pages always have the library to show.
/// </summary>
internal static class StreamingCatalog
{
    private static bool IsOpen => PlayerSettingsStore.Instance.StreamingEnabled && RiseNetwork.IsOnline;

    /// <summary>Searches the whole catalogue; null when there is none to search or the search failed.</summary>
    internal static async Task<StreamingSearchResults?> SearchAsync(string term, CancellationToken cancellationToken) =>
        IsOpen ? await StreamingShell.Client.SearchAsync(term, cancellationToken).ConfigureAwait(false) : null;

    /// <summary>
    /// The next results of one kind after the <paramref name="first"/> that <see cref="SearchAsync"/> gave; null when
    /// they could not be read.
    /// </summary>
    internal static async Task<IReadOnlyList<StreamingHomeItem>?> SearchFurtherAsync(
        string term, SearchCategory category, IReadOnlyList<StreamingHomeItem> first, CancellationToken cancellationToken) =>
        IsOpen ? await StreamingShell.Client.SearchFurtherAsync(term, category, first, cancellationToken).ConfigureAwait(false) : null;

    /// <summary>
    /// The catalogue's page for an artist. <paramref name="known"/> is the artist on the service a page was opened from;
    /// without it, or when that is another service, the artist is found by exact name.
    /// </summary>
    internal static async Task<StreamingArtistPage?> GetArtistAsync(string name, StreamingArtistRef? known, CancellationToken cancellationToken) =>
        IsOpen ? await StreamingShell.Client.ArtistAsync(name, known, cancellationToken).ConfigureAwait(false) : null;

    /// <summary>The songs of an artist's releases, release by release; null when they could not be read.</summary>
    internal static async Task<IReadOnlyList<StreamingAlbumSongs>?> GetSongsAsync(StreamingArtistCatalog artist, CancellationToken cancellationToken) =>
        IsOpen ? await StreamingShell.Client.SongsOfAsync(artist, cancellationToken).ConfigureAwait(false) : null;

    /// <summary>
    /// The music videos Apple Music lists for an album, found by one of its <paramref name="paths"/> or else by name, so
    /// an album of local files has its videos too. None for a Spotify album.
    /// </summary>
    internal static async Task<IReadOnlyList<StreamingHomeItem>> GetAlbumVideosAsync(
        string title, string artist, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (!IsOpen) return Array.Empty<StreamingHomeItem>();
        return await StreamingShell.Client.AlbumVideosAsync(title, artist, paths, cancellationToken).ConfigureAwait(false);
    }
}
