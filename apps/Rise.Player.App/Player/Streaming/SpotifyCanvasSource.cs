using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Finds an album's Spotify Canvas, the looping video Spotify shows behind a track, for any album: one from Spotify by
/// its link, any other (local or Apple Music) by finding it on Spotify by title and artist. The album's first track
/// with a canvas gives the video. Needs a signed-in Spotify account; null when there is none or no track has a canvas.
/// </summary>
internal static class SpotifyCanvasSource
{
    private static readonly Uri CanvasEndpoint = new("https://spclient.wg.spotify.com/canvaz-cache/v0/canvases");

    // One lookup per album for the session, shared by every page that shows it; an album without a canvas stays known.
    // A lookup that failed is not kept, and is tried again.
    private static readonly SessionLookupCache<CanvasAnswer> Cache = new(comparer: StringComparer.OrdinalIgnoreCase);

    // What Spotify said about an album: its canvas, or that it has none.
    private sealed record CanvasAnswer(Uri? Video);

    internal static async Task<Uri?> FindForAlbumAsync(string albumTitle, string artist, string? albumUrl, CancellationToken cancellationToken)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.Spotify);
        var spotifyAlbumId = albumUrl is not null && SpotifyLinkParser.TryParseUrl(albumUrl, out var link) && link.Kind == SpotifyLinkKind.Album
            ? link.Id
            : null;
        if (session is null || (spotifyAlbumId is null && string.IsNullOrWhiteSpace(albumTitle)))
            return null;

        var key = spotifyAlbumId ?? $"{artist.Trim()}\n{albumTitle.Trim()}";
        // The lookup outlives the page that started it, so a quick visit still fills the cache for the next.
        var answer = await Cache.GetOrAddAsync(key, () => LookUpAsync(albumTitle, artist, spotifyAlbumId, session), cancellationToken).ConfigureAwait(false);
        return answer?.Video;
    }

    private static async Task<CanvasAnswer?> LookUpAsync(string albumTitle, string artist, string? albumId, StreamingSession session)
    {
        try
        {
            albumId ??= await FindAlbumIdAsync(albumTitle, artist, session).ConfigureAwait(false);
            if (albumId is null) return new CanvasAnswer(null);
            var songs = await SpotifyResolver.GetAlbumSongsAsync(albumId, session, CancellationToken.None).ConfigureAwait(false);
            var tracks = songs.Select(song => song.QueuePath).OfType<string>().ToArray();
            // An album always has songs, so none means the read did not work.
            if (tracks.Length == 0) return null;

            var videos = await GetCanvasesAsync(tracks, session).ConfigureAwait(false);
            var byTrack = videos.GroupBy(video => video.TrackUri, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Url, StringComparer.Ordinal);
            var url = tracks.Select(track => byTrack.GetValueOrDefault(track)).FirstOrDefault(found => found is not null);
            return new CanvasAnswer(url is null ? null : new Uri(url));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Append("streaming.log", $"Spotify Canvas lookup failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<string?> FindAlbumIdAsync(string albumTitle, string artist, StreamingSession session)
    {
        var json = await SpotifyPathfinder.SearchAsync(session, $"{albumTitle} {artist}".Trim(), limit: 10, CancellationToken.None).ConfigureAwait(false);
        return json is null ? null : SpotifySearchParser.FindAlbumId(json, albumTitle, artist);
    }

    private static async Task<IReadOnlyList<SpotifyCanvasVideo>> GetCanvasesAsync(IReadOnlyList<string> trackUris, StreamingSession session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, CanvasEndpoint)
        {
            Content = new ByteArrayContent(SpotifyCanvasProtocol.EncodeRequest(trackUris))
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/protobuf"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        foreach (var header in SpotifyPathfinder.Headers(session))
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);

        using var response = await StreamingHttp.Shared.SendAsync(request).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            AppLog.Append("streaming.log", $"Spotify Canvas answered {(int)response.StatusCode} ({CanvasEndpoint.Host}{CanvasEndpoint.AbsolutePath}).");
            return Array.Empty<SpotifyCanvasVideo>();
        }
        return SpotifyCanvasProtocol.ParseResponse(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
    }
}
