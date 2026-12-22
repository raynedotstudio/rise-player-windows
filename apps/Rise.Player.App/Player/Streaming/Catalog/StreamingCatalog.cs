using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// The whole catalogue of the streaming service the user is signed in to, for search and artist pages. There is none
/// while streaming is off, nobody is signed in or the PC is offline. A request that fails gives nothing and is
/// logged: the pages always have the library to show.
/// </summary>
internal static class StreamingCatalog
{
    /// <summary>How many results of each kind one search request gives.</summary>
    internal const int SearchPageSize = 25;
    // Read together when one kind is asked for, which makes 125 results of it. Past that they have little to do with the search.
    private const int FurtherSearchPages = 4;

    // Kept for the session, so going back to a search or an artist shows it at once. Failures are not kept.
    private static readonly SessionLookupCache<StreamingSearchResults> Searches = new(capacity: 64, StringComparer.OrdinalIgnoreCase);
    private static readonly SessionLookupCache<IReadOnlyList<StreamingHomeItem>> FurtherResults = new(capacity: 64, StringComparer.OrdinalIgnoreCase);
    private static readonly SessionLookupCache<StreamingArtistPage> Artists = new(capacity: 64);

    /// <summary>Searches the whole catalogue; null when there is none to search or the search failed.</summary>
    internal static Task<StreamingSearchResults?> SearchAsync(string term, CancellationToken cancellationToken) =>
        AskAsync(catalog => Searches.GetOrAddAsync(
            $"{catalog.CacheKey}\n{term}",
            () => catalog.SearchAsync(term, SearchCategory.All, offset: 0, CancellationToken.None),
            cancellationToken), cancellationToken);

    /// <summary>
    /// The next results of one kind after the <paramref name="first"/> that <see cref="SearchAsync"/> gave; null when
    /// they could not be read.
    /// </summary>
    internal static Task<IReadOnlyList<StreamingHomeItem>?> SearchFurtherAsync(
        string term, SearchCategory category, IReadOnlyList<StreamingHomeItem> first, CancellationToken cancellationToken) =>
        AskAsync(catalog => FurtherResults.GetOrAddAsync($"{catalog.CacheKey}\n{category}\n{term}", async () =>
        {
            var pages = await Task.WhenAll(Enumerable.Range(1, FurtherSearchPages).Select(page =>
                catalog.SearchAsync(term, category, page * SearchPageSize, CancellationToken.None))).ConfigureAwait(false);
            return pages.Any(page => page is not null) ? StreamingSearchResults.Further(first, pages, category) : null;
        }, cancellationToken), cancellationToken);

    /// <summary>
    /// The catalogue's page for an artist, whose whole never fails: a part that cannot be read leaves what there was at
    /// the start, and is asked for again next time. <paramref name="known"/> is the artist on the service a page was
    /// opened from; without it, or when that is another service, the artist is found by exact name.
    /// </summary>
    internal static Task<StreamingArtistPage?> GetArtistAsync(string name, StreamingArtistRef? known, CancellationToken cancellationToken) =>
        AskAsync(catalog =>
        {
            var artist = known?.Provider == catalog.Provider ? known : null;
            var key = $"{catalog.CacheKey}\n{artist?.Id ?? name.Trim().ToUpperInvariant()}";
            return Artists.GetOrAddAsync(key, async () =>
            {
                artist ??= await catalog.FindArtistAsync(name, CancellationToken.None).ConfigureAwait(false);
                if (artist is null || await catalog.GetArtistAsync(artist, CancellationToken.None).ConfigureAwait(false) is not { } page) return null;
                return page with { Whole = WholeOrStartAsync(page, key) };
            }, cancellationToken);
        }, cancellationToken);

    private static async Task<StreamingArtistCatalog> WholeOrStartAsync(StreamingArtistPage page, string key)
    {
        try
        {
            return await page.Whole.ConfigureAwait(false);
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            LogFailure(ex);
            Artists.Remove(key);
            return page.Start;
        }
    }

    /// <summary>The songs of an artist's releases, release by release; null when they could not be read.</summary>
    internal static Task<IReadOnlyList<StreamingAlbumSongs>?> GetSongsAsync(StreamingArtistCatalog artist, CancellationToken cancellationToken) =>
        AskAsync(async catalog =>
        {
            var albums = await catalog.GetSongsAsync(artist.Releases, cancellationToken).ConfigureAwait(false);
            return albums.Count > 0 ? albums : null;
        }, cancellationToken);

    // Off the UI thread: opening the catalogue reads the saved sign-in, which decrypts a file.
    private static Task<T?> AskAsync<T>(Func<IStreamingCatalog, Task<T?>> ask, CancellationToken cancellationToken) where T : class =>
        Task.Run(async () =>
        {
            try
            {
                return Open() is { } catalog ? await ask(catalog).ConfigureAwait(false) : null;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsReadFailure(ex))
            {
                LogFailure(ex);
                return null;
            }
        }, cancellationToken);

    private static bool IsReadFailure(Exception ex) =>
        ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException;

    private static void LogFailure(Exception ex) =>
        AppLog.Append("streaming.log", $"The service's catalogue could not be read: {ex.Message}");

    private static IStreamingCatalog? Open()
    {
        if (!PlayerSettingsStore.Instance.StreamingEnabled || !NetworkStatus.HasInternetAccess() ||
            StreamingSessionStore.SignedInProvider is not { } provider ||
            StreamingSessionStore.Load(provider) is not { } session) return null;
        return provider == StreamingProvider.Spotify
            ? SpotifyPathfinder.IsUsable(session) ? new SpotifyCatalog(session) : null
            : AppleMusicApi.IsUsable(session) ? new AppleMusicCatalog(session) : null;
    }
}
