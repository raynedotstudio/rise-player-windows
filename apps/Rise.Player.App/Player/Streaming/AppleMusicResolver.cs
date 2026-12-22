using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Expands Apple Music links into songs, and looks up Apple Music metadata/artwork for tracks found on other services.
/// Signed in, every kind of link (including playlists, mixes and library items) is read from the Apple Music API and
/// its songs carry an Apple Music id, so a subscriber hears them in full. Signed out, songs, albums and artists are
/// read from the public iTunes Lookup API.
/// </summary>
internal static class AppleMusicResolver
{
    internal const string LookupEndpoint = "https://itunes.apple.com/lookup";
    private const string SearchEndpoint = "https://itunes.apple.com/search";

    private readonly record struct CachedTrack(MusicTrack? Value);

    private static readonly ConcurrentDictionary<string, MusicTrack[]> LookupCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, CachedTrack> TrackSearchCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, MusicTrack[]> AlbumSearchCache = new(StringComparer.Ordinal);
    // One request per catalog album for the session answers both things the album page asks of it: its artist, for
    // More albums, and its music videos. A request that failed is not kept, so the next visit asks again.
    private static readonly SessionLookupCache<AppleMusicCatalogAlbum> CatalogAlbumCache = new();

    private static string SessionExpiredMessage => Strings.Get("Vm_AppleMusic_SessionExpired.Text");

    internal static async Task<AppleMusicResolution> ResolveAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!AppleMusicLink.TryParse(url, out var link))
            return AppleMusicResolution.Failure(Strings.Get("Vm_AppleMusic_LinkNotSupported.Text"));

        var session = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        if (link.StationApiPath is { } stationPath)
            return await ResolveStationAsync(session, stationPath, cancellationToken).ConfigureAwait(false);
        if (link.Kind == AppleMusicLinkKind.MusicVideo)
            return await ResolveMusicVideoAsync(session, link, cancellationToken).ConfigureAwait(false);
        if (link.TracksApiPath is not { } tracksPath)
            return AppleMusicResolution.Failure("Apple Music returned no playable tracks for this link.");

        var sessionExpired = false;
        if (AppleMusicApi.IsUsable(session))
        {
            try
            {
                var tracks = await AppleMusicApi.GetAllTracksAsync(session, tracksPath, cancellationToken).ConfigureAwait(false);
                if (tracks.Count > 0) return AppleMusicResolution.Success(tracks);
            }
            catch (UnauthorizedAccessException)
            {
                sessionExpired = true;
            }
        }

        if (link.LookupId is { } lookupId)
        {
            var tracks = await LookupAsync(lookupId, link.Storefront, cancellationToken).ConfigureAwait(false);
            if (tracks.Count > 0) return AppleMusicResolution.Success(tracks);
        }

        AppLog.Append("streaming.log", $"Apple Music {link.Kind} {link.Id} gave no songs (signed in: {session is not null}, expired: {sessionExpired}).");
        return AppleMusicResolution.Failure(sessionExpired
            ? SessionExpiredMessage
            : session is null && link.LookupId is null
                ? "Sign in to Apple Music in Settings > Streaming services to open playlists, mixes and library items."
                : "Apple Music returned no playable tracks for this link.");
    }

    // A station is one endless queue item: Apple Music's own player picks each song, so it needs a signed-in subscriber.
    private static async Task<AppleMusicResolution> ResolveStationAsync(StreamingSession? session, string path, CancellationToken cancellationToken)
    {
        if (!AppleMusicApi.IsUsable(session))
            return AppleMusicResolution.Failure("Sign in to Apple Music in Settings > Streaming services to play radio stations.");
        try
        {
            var json = await AppleMusicApi.GetAsync(session, path, cancellationToken).ConfigureAwait(false);
            if (json is not null && AppleMusicApiParser.ParseStation(json) is { } station)
                return AppleMusicResolution.Success(new[] { station });
        }
        catch (UnauthorizedAccessException)
        {
            return AppleMusicResolution.Failure(SessionExpiredMessage);
        }
        AppLog.Append("streaming.log", $"Apple Music station {path} could not be read.");
        return AppleMusicResolution.Failure("Apple Music couldn't open this station.");
    }

    // A music video is one item to watch, not a list of songs. One that a card already lists needs no request and no
    // sign-in; any other is read from the catalog. Where it then plays from is MusicVideoResolver's decision.
    private static async Task<AppleMusicResolution> ResolveMusicVideoAsync(StreamingSession? session, AppleMusicLink link, CancellationToken cancellationToken)
    {
        try
        {
            if (await AppleMusicVideos.FindAsync(link, session, cancellationToken).ConfigureAwait(false) is { } video)
                return AppleMusicResolution.Success(new[] { AppleMusicVideos.ToTrack(video) });
        }
        catch (UnauthorizedAccessException)
        {
            return AppleMusicResolution.Failure(SessionExpiredMessage);
        }
        if (!AppleMusicApi.IsUsable(session)) return AppleMusicResolution.Failure(Strings.Get("Vm_MusicVideo_SignIn.Text"));
        AppLog.Append("streaming.log", $"Apple Music video {link.Id} could not be read.");
        return AppleMusicResolution.Failure(Strings.Get("Vm_MusicVideo_NotFound.Text"));
    }

    /// <summary>
    /// A catalog album's first artist and music videos, from one request shared by everything that asks about the
    /// album; null when the request fails. The request outlives the caller, so a page left early still fills the cache.
    /// </summary>
    internal static Task<AppleMusicCatalogAlbum?> GetCatalogAlbumAsync(StreamingSession session, string storefront, string albumId, CancellationToken cancellationToken) =>
        CatalogAlbumCache.GetOrAddAsync($"{storefront}/{albumId}", () => LoadCatalogAlbumAsync(session, storefront, albumId), cancellationToken);

    private static async Task<AppleMusicCatalogAlbum?> LoadCatalogAlbumAsync(StreamingSession session, string storefront, string albumId)
    {
        var json = await AppleMusicApi.GetAsync(session, $"catalog/{storefront}/albums/{albumId}?include=artists&views=related-videos").ConfigureAwait(false);
        return json is null ? null : AppleMusicApiParser.ParseCatalogAlbum(json, storefront);
    }

    private const int MaxArtistAlbumPages = 3;

    /// <summary>
    /// The artist's catalog albums from the Apple Music API, all editions included; null when Apple Music is not signed
    /// in, so the caller can use another source. The artist is taken from <paramref name="albumUrl"/> when it is an
    /// Apple Music album, which tells same-named artists apart; otherwise it is the artist named exactly so.
    /// </summary>
    internal static async Task<IReadOnlyList<CatalogAlbum>?> GetArtistAlbumsAsync(string artistName, string? albumUrl, CancellationToken cancellationToken = default)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        if (!AppleMusicApi.IsUsable(session)) return null;
        var storefront = AppleMusicApi.StorefrontOf(session);
        try
        {
            string? artistId = null;
            if (albumUrl is not null && AppleMusicLink.TryParse(albumUrl, out var link) &&
                link.Kind == AppleMusicLinkKind.Album && link.LookupId is { } albumId)
                artistId = (await GetCatalogAlbumAsync(session, storefront, albumId, cancellationToken).ConfigureAwait(false))?.ArtistId;
            if (artistId is null)
            {
                var term = Uri.EscapeDataString(artistName.Trim());
                var searchJson = await AppleMusicApi.GetAsync(session, $"catalog/{storefront}/search?types=artists&limit=5&term={term}", cancellationToken).ConfigureAwait(false);
                if (searchJson is not null) artistId = AppleMusicApiParser.ParseArtistSearch(searchJson, artistName);
            }
            if (artistId is null) return Array.Empty<CatalogAlbum>();

            var albums = new List<CatalogAlbum>();
            string? next = $"catalog/{storefront}/artists/{artistId}/albums?limit=100";
            for (var page = 0; next is not null && page < MaxArtistAlbumPages; page++)
            {
                var json = await AppleMusicApi.GetAsync(session, next, cancellationToken).ConfigureAwait(false);
                if (json is null) break;
                var (pageAlbums, pageNext) = AppleMusicApiParser.ParseAlbums(json);
                albums.AddRange(pageAlbums);
                next = pageNext;
            }
            return albums;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A playlist's name, curator, description and artwork; null when signed out or the link is not a playlist.</summary>
    internal static async Task<StreamingPlaylistDetails?> GetPlaylistDetailsAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!AppleMusicLink.TryParse(url, out var link) || link.PlaylistApiPath is not { } path) return null;
        var session = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        if (!AppleMusicApi.IsUsable(session)) return null;
        try
        {
            var json = await AppleMusicApi.GetAsync(session, path, cancellationToken).ConfigureAwait(false);
            return json is null ? null : AppleMusicApiParser.ParsePlaylist(json);
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The public iTunes Lookup API. limit=200 expands albums and artists into their songs instead of a single result.
    private static async Task<IReadOnlyList<MusicTrack>> LookupAsync(string lookupId, string storefront, CancellationToken cancellationToken)
    {
        var key = $"{storefront}/{lookupId}";
        if (LookupCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            var uri = new Uri($"{LookupEndpoint}?id={lookupId}&entity=song&limit=200&country={storefront}");
            var json = await StreamingHttp.GetStringAsync(uri, 2 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
            var tracks = AppleMusicLinkParser.ParseTracks(json).ToArray();
            if (tracks.Length > 0) LookupCache[key] = tracks;
            return tracks;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return Array.Empty<MusicTrack>();
        }
    }

    // Finds the Apple Music song that best matches a stream's title and artist. Null when there is no match.
    internal static async Task<MusicTrack?> FindTrackAsync(string title, string artist, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var key = $"{artist.Trim()}\n{title.Trim()}".ToLowerInvariant();
        if (TrackSearchCache.TryGetValue(key, out var cached)) return cached.Value;

        var term = Uri.EscapeDataString($"{artist} {title}".Trim());
        try
        {
            var uri = new Uri($"{SearchEndpoint}?term={term}&entity=song&limit=8&country=us");
            var json = await StreamingHttp.GetStringAsync(uri, 1024 * 1024, cancellationToken).ConfigureAwait(false);
            var match = AppleMusicLinkParser.FindBestMatch(AppleMusicLinkParser.ParseTracks(json), title, artist);
            TrackSearchCache[key] = new CachedTrack(match);
            return match;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    // Returns the Apple songs of an album in one request, so an album link's tracks share metadata and artwork.
    internal static async Task<IReadOnlyList<MusicTrack>> SearchAlbumAsync(string artist, string album, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(album)) return Array.Empty<MusicTrack>();
        var key = $"{artist.Trim()}\n{album.Trim()}".ToLowerInvariant();
        if (AlbumSearchCache.TryGetValue(key, out var cached)) return cached;

        var term = Uri.EscapeDataString($"{artist} {album}".Trim());
        try
        {
            var uri = new Uri($"{SearchEndpoint}?term={term}&entity=song&limit=50&country=us");
            var json = await StreamingHttp.GetStringAsync(uri, 2 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
            var tracks = AppleMusicLinkParser.ParseTracks(json).ToArray();
            var albumKey = YouTubeAlbumMatcher.Key(YouTubeAlbumMatcher.StripEdition(album));
            var sameAlbum = tracks.Where(track => albumKey.Length == 0 ||
                YouTubeAlbumMatcher.Key(YouTubeAlbumMatcher.StripEdition(track.Album)) == albumKey).ToArray();
            var result = sameAlbum.Length > 0 ? sameAlbum : tracks;
            AlbumSearchCache[key] = result;
            return result;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return Array.Empty<MusicTrack>();
        }
    }
}

internal readonly record struct AppleMusicResolution(IReadOnlyList<MusicTrack> Tracks, string? Error)
{
    internal static AppleMusicResolution Success(IReadOnlyList<MusicTrack> tracks) => new(tracks, null);

    internal static AppleMusicResolution Failure(string error) => new(Array.Empty<MusicTrack>(), error);
}
