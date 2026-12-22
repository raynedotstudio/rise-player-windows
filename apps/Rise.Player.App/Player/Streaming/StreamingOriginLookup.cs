using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Finds the album and artist a streaming song or album belongs to, by its id on its own service: the Apple Music
/// API (the public iTunes Lookup when signed out) or Spotify's web player queries. Null when the service cannot say,
/// so the caller falls back to the names the item carries.
/// </summary>
internal static class StreamingOriginLookup
{
    // One lookup per item for the session, shared by every menu and link that asks for it. A lookup that found
    // nothing is not kept, so asking again tries again: back online, signed in, or with a query Spotify has since
    // changed.
    private static readonly SessionLookupCache<StreamingItemOrigin> Cache = new();

    internal static Task<StreamingItemOrigin?> FindAsync(StreamingItemRef item, CancellationToken cancellationToken)
    {
        // An artist is not part of anything further.
        if (item.Kind == StreamingRefKind.Artist) return Task.FromResult<StreamingItemOrigin?>(null);

        // The lookup runs off the UI thread (reading the saved sign-in decrypts a file) and outlives the caller, so
        // an answer that arrives after the user has moved on is there the next time.
        return Cache.GetOrAddAsync(item.CacheKey, () => Task.Run(() => LookUpAsync(item)), cancellationToken);
    }

    private static async Task<StreamingItemOrigin?> LookUpAsync(StreamingItemRef item)
    {
        if (!NetworkStatus.HasInternetAccess()) return null;
        try
        {
            return item.Provider == StreamingProvider.AppleMusic
                ? await FromAppleMusicAsync(item).ConfigureAwait(false)
                : await FromSpotifyAsync(item).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            AppLog.Append("streaming.log", $"Origin lookup for {item.Provider} {item.Kind} failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<StreamingItemOrigin?> FromAppleMusicAsync(StreamingItemRef item)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        // The account's storefront comes before the one the item's link names: a link can come from another country,
        // and a song in a personal playlist is linked under the default storefront whatever the account's is.
        var storefront = AppleMusicApi.StorefrontOf(session, item.Storefront);
        if (AppleMusicApi.IsUsable(session))
        {
            try
            {
                if (await FromAppleMusicApiAsync(item, session, storefront).ConfigureAwait(false) is { } origin) return origin;
            }
            catch (UnauthorizedAccessException)
            {
                // An expired sign-in still leaves the public lookup.
            }
        }
        return await FromPublicLookupAsync(item, storefront).ConfigureAwait(false);
    }

    private static async Task<StreamingItemOrigin?> FromAppleMusicApiAsync(StreamingItemRef item, StreamingSession session, string storefront)
    {
        var isSong = item.Kind == StreamingRefKind.Song;
        var resources = isSong ? "songs" : "albums";
        var id = item.Id;
        if (item.IsLibraryId)
        {
            // A library item is found in the catalog first. An upload has no catalog match, so no album or artist there.
            var match = isSong
                ? AppleMusicLibrarySongs.FindCatalogIdAsync(session, id)
                : AppleMusicApi.FindCatalogIdAsync(session, resources, id);
            if (await match.ConfigureAwait(false) is not { } catalogId) return null;
            id = catalogId;
        }

        var include = isSong ? "albums,artists" : "artists";
        var json = await AppleMusicApi.GetAsync(session, $"catalog/{storefront}/{resources}/{id}?include={include}").ConfigureAwait(false);
        return json is null ? null : AppleMusicApiParser.ParseOrigin(json);
    }

    // Apple's public lookup names a catalog song's or album's album and artist without a sign-in.
    private static async Task<StreamingItemOrigin?> FromPublicLookupAsync(StreamingItemRef item, string storefront)
    {
        if (item.IsLibraryId) return null;
        var json = await StreamingProviderHttp.TryGetPublicJsonAsync($"{AppleMusicResolver.LookupEndpoint}?id={item.Id}&country={storefront}").ConfigureAwait(false);
        return json is null ? null : AppleMusicLinkParser.ParseLookupOrigin(json, storefront);
    }

    private static async Task<StreamingItemOrigin?> FromSpotifyAsync(StreamingItemRef item)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.Spotify);
        if (session is null || string.IsNullOrWhiteSpace(session.AccessToken)) return null;
        if (item.Kind == StreamingRefKind.Song)
        {
            var trackJson = await SpotifyResolver.QueryTrackAsync(item.Id, session, CancellationToken.None).ConfigureAwait(false);
            return trackJson is null ? null : SpotifyCatalogParser.ParseTrackOrigin(trackJson);
        }
        var albumJson = await SpotifyResolver.QueryAlbumAsync(item.Id, session, limit: 1, CancellationToken.None).ConfigureAwait(false);
        return albumJson is null ? null : SpotifyCatalogParser.ParseAlbumOrigin(albumJson);
    }
}
