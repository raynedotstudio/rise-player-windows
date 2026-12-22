using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Music videos from Apple Music's catalog: an album's videos, for the album page, and one video by its link, for
/// playing it. An album's videos are read with the signed-in account, so they are offered only while streaming is on,
/// Apple Music is signed in and the PC is online; anything else, a Spotify album, or a lookup that fails, gives none.
/// </summary>
internal static class AppleMusicVideos
{
    private const int MaxAlbumVideos = 24;
    private const int MaxKnownVideos = 2048;

    // One lookup per album and storefront for the session, shared by every visit to its page. An album with no videos
    // stays known; a lookup that failed is not kept, so the next visit asks again.
    private static readonly SessionLookupCache<IReadOnlyList<StreamingHomeItem>> AlbumCache = new(comparer: StringComparer.OrdinalIgnoreCase);

    // Every video listed so far, by catalog id, so playing one does not ask Apple again for what its card shows.
    private static readonly ConcurrentDictionary<string, StreamingHomeItem> Known = new(StringComparer.Ordinal);

    /// <summary>
    /// The music videos Apple Music lists for an album. The album is found by its own Apple Music link, then by one
    /// of its Apple Music songs (<paramref name="paths"/> holds either), then by title and artist, so an album of
    /// local files has its videos too. Never throws for a network or sign-in failure.
    /// </summary>
    internal static Task<IReadOnlyList<StreamingHomeItem>> FindForAlbumAsync(string title, string artist, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        // Off the UI thread: reading the saved sign-in decrypts a file.
        Task.Run(() => FindForAlbumCoreAsync(title, artist, paths, cancellationToken), cancellationToken);

    private static async Task<IReadOnlyList<StreamingHomeItem>> FindForAlbumCoreAsync(string title, string artist, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (!PlayerSettingsStore.Instance.StreamingEnabled || !NetworkStatus.HasInternetAccess()) return Array.Empty<StreamingHomeItem>();
        // A Spotify album has no query: Apple Music's videos are not put on its page.
        if (AppleMusicAlbumQuery.For(title, artist, paths) is not { } query) return Array.Empty<StreamingHomeItem>();
        var session = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        if (!AppleMusicApi.IsUsable(session)) return Array.Empty<StreamingHomeItem>();

        var storefront = AppleMusicApi.StorefrontOf(session);
        // The lookup outlives the page that asked, so a quick visit still fills the cache for the next.
        var videos = await AlbumCache.GetOrAddAsync($"{storefront}\n{query.CacheKey}", () => LookUpAsync(session, storefront, query), cancellationToken).ConfigureAwait(false);
        return videos ?? Array.Empty<StreamingHomeItem>();
    }

    /// <summary>
    /// The video an Apple Music music-video link names: the one a card already lists, or else read from the catalog,
    /// which needs a usable <paramref name="session"/>. Null when it cannot be found.
    /// </summary>
    internal static async Task<StreamingHomeItem?> FindAsync(AppleMusicLink link, StreamingSession? session, CancellationToken cancellationToken)
    {
        if (Known.TryGetValue(link.Id, out var known)) return known;
        if (link.MusicVideoApiPath is not { } path || !AppleMusicApi.IsUsable(session)) return null;
        var json = await AppleMusicApi.GetAsync(session, path, cancellationToken).ConfigureAwait(false);
        var video = json is null ? null : AppleMusicApiParser.ParseMusicVideos(json, link.Storefront).FirstOrDefault();
        if (video is not null) Remember(video);
        return video;
    }

    /// <summary>
    /// Notes a video a page lists, so playing it needs no request. A full list is emptied, not trimmed: a video
    /// dropped from it only costs one catalog request when it is played.
    /// </summary>
    internal static void Remember(StreamingHomeItem video)
    {
        if (Known.Count >= MaxKnownVideos) Known.Clear();
        Known[video.Id] = video;
    }

    /// <summary>
    /// A video as the one item that plays it. It carries its catalog id but no Apple Music song id: it is not a song
    /// Apple Music's player can be handed.
    /// </summary>
    internal static MusicTrack ToTrack(StreamingHomeItem video) =>
        new(video.Title, video.Subtitle, Album: string.Empty, video.ArtworkUrl, video.PreviewUrl, video.Duration, video.Id) { IsVideo = true };

    // null is a lookup that could not be made; an empty list is an album Apple Music lists no videos for.
    private static async Task<IReadOnlyList<StreamingHomeItem>?> LookUpAsync(StreamingSession session, string storefront, AppleMusicAlbumQuery query)
    {
        try
        {
            var found = await FindAlbumIdAsync(session, storefront, query).ConfigureAwait(false);
            if (found.Failed) return null;
            if (found.AlbumId is null) return Array.Empty<StreamingHomeItem>();

            var album = await AppleMusicResolver.GetCatalogAlbumAsync(session, storefront, found.AlbumId, CancellationToken.None).ConfigureAwait(false);
            if (album is null) return null;
            var videos = album.Videos.Take(MaxAlbumVideos).ToArray();
            foreach (var video in videos) Remember(video);
            return videos;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            AppLog.Append("streaming.log", $"Album music videos could not be read: {ex.Message}");
            return null;
        }
    }

    // Failed tells a request that did not go through from an album Apple Music does not have.
    private readonly record struct AlbumLookup(string? AlbumId, bool Failed = false);

    private static async Task<AlbumLookup> FindAlbumIdAsync(StreamingSession session, string storefront, AppleMusicAlbumQuery query)
    {
        if (query.Album is { } album)
        {
            if (!album.IsLibrary) return new AlbumLookup(album.Id);
            // An album in the user's library is found in the catalog first. An upload has no match there, which
            // cannot be told from a request that failed, so it is asked about again on the next visit.
            var catalogId = await AppleMusicApi.FindCatalogIdAsync(session, "albums", album.Id).ConfigureAwait(false);
            return new AlbumLookup(catalogId, Failed: catalogId is null);
        }

        // An Apple Music song names its own album exactly, where a search by name could find a namesake.
        if (query.Song is { } song &&
            (await StreamingOriginLookup.FindAsync(song, CancellationToken.None).ConfigureAwait(false))?.Album?.Id is { } albumId &&
            AppleMusicLink.IsNumeric(albumId))
            return new AlbumLookup(albumId);

        // Without an artist, a title alone ("Greatest Hits") would bring up someone else's album.
        if (string.IsNullOrWhiteSpace(query.Title) || string.IsNullOrWhiteSpace(query.Artist)) return new AlbumLookup(null);
        var term = Uri.EscapeDataString($"{query.Artist} {query.Title}".Trim());
        var search = await AppleMusicApi.GetAsync(session, $"catalog/{storefront}/search?types=albums&limit=10&term={term}").ConfigureAwait(false);
        return search is null
            ? new AlbumLookup(null, Failed: true)
            : new AlbumLookup(AppleMusicApiParser.ParseAlbumSearch(search, query.Title, query.Artist));
    }
}
