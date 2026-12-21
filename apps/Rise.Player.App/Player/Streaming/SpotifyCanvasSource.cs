using System;
using System.Collections.Concurrent;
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
    private static readonly ConcurrentDictionary<string, Task<Uri?>> Cache = new(StringComparer.OrdinalIgnoreCase);

    internal static Task<Uri?> FindForAlbumAsync(string albumTitle, string artist, string? albumUrl, CancellationToken cancellationToken)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.Spotify);
        var spotifyAlbumId = albumUrl is not null && SpotifyLinkParser.TryParseUrl(albumUrl, out var link) && link.Kind == SpotifyLinkKind.Album
            ? link.Id
            : null;
        if (session is null || (spotifyAlbumId is null && string.IsNullOrWhiteSpace(albumTitle)))
            return Task.FromResult<Uri?>(null);

        var key = spotifyAlbumId ?? $"{artist.Trim()}\n{albumTitle.Trim()}";
        // The lookup outlives the page that started it, so a quick visit still fills the cache for the next.
        return Cache.GetOrAdd(key, _ => LookUpAsync(albumTitle, artist, spotifyAlbumId, session)).WaitAsync(cancellationToken);
    }

    private static async Task<Uri?> LookUpAsync(string albumTitle, string artist, string? albumId, StreamingSession session)
    {
        try
        {
            albumId ??= await FindAlbumIdAsync(albumTitle, artist, session).ConfigureAwait(false);
            if (albumId is null) return null;
            var tracks = await SpotifyResolver.GetAlbumTrackUrisAsync(albumId, session, CancellationToken.None).ConfigureAwait(false);
            if (tracks.Count == 0) return null;

            var videos = await GetCanvasesAsync(tracks, session).ConfigureAwait(false);
            var byTrack = videos.GroupBy(video => video.TrackUri, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Url, StringComparer.Ordinal);
            var url = tracks.Select(track => byTrack.GetValueOrDefault(track)).FirstOrDefault(found => found is not null);
            return url is null ? null : new Uri(url);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Append("streaming.log", $"Spotify Canvas lookup failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<string?> FindAlbumIdAsync(string albumTitle, string artist, StreamingSession session)
    {
        var json = await SpotifyHomeProvider.QueryPathfinderAsync(
            "searchDesktop",
            new Dictionary<string, object?>
            {
                ["searchTerm"] = $"{albumTitle} {artist}".Trim(),
                ["offset"] = 0,
                ["limit"] = 10,
                ["numberOfTopResults"] = 5,
                ["includeAudiobooks"] = false,
                ["includeArtistHasConcertsField"] = false,
                ["includePreReleases"] = false,
                ["includeLocalConcertsField"] = false,
                ["includeAuthors"] = false
            },
            session.AccessToken,
            SpotifyHomeProvider.CreateWebPlayerHeaders(session),
            throwOnUnauthorized: false,
            CancellationToken.None).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(json) ? null : SpotifySearchParser.FindAlbumId(json, albumTitle, artist);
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
        foreach (var header in SpotifyHomeProvider.CreateWebPlayerHeaders(session))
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
