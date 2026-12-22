using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>
/// Reads Spotify track, album and playlist links, then enriches the tracks with Apple Music
/// metadata and high-resolution artwork so playback uses the same look as an Apple Music link.
/// </summary>
internal static class SpotifyResolver
{
    // How many of an album's tracks are read: enough for nearly every album in one request.
    private const int AlbumTrackLimit = 50;

    internal static async Task<MusicCollection> ResolveAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!SpotifyLinkParser.TryParseUrl(url, out var link))
            return MusicCollection.Failure("This is not a recognised Spotify track, album, artist or playlist link.");

        try
        {
            var tracks = await TryResolveViaApiAsync(link, cancellationToken).ConfigureAwait(false);
            if (tracks.Count == 0)
            {
                try
                {
                    var html = await StreamingHttp.GetStringAsync(new Uri(SpotifyLinkParser.EmbedUrl(link)), 1024 * 1024, cancellationToken).ConfigureAwait(false);
                    tracks = SpotifyLinkParser.ParseEmbedHtml(html);
                }
                catch (HttpRequestException)
                {
                    // Embed endpoint may return 403; fall through to oEmbed / Apple Music fallback.
                }
            }
            if (tracks.Count == 0 && link.Kind == SpotifyLinkKind.Track)
            {
                var fallback = await ReadOEmbedTrackAsync(url, cancellationToken).ConfigureAwait(false);
                if (fallback is not null) tracks = new[] { fallback };
            }
            if (tracks.Count == 0)
                return MusicCollection.Failure("Spotify returned no readable tracks for this link.");
            tracks = WithSpotifyIds(tracks, link);

            var enriched = await EnrichWithAppleAsync(tracks, cancellationToken).ConfigureAwait(false);
            return MusicCollection.Success(enriched);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return MusicCollection.Failure("Couldn't reach Spotify to read this link.");
        }
    }

    /// <summary>A Spotify playlist's name, curator, description and cover, or null when it cannot be read.</summary>
    internal static async Task<StreamingPlaylistDetails?> GetPlaylistDetailsAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!SpotifyLinkParser.TryParseUrl(url, out var link) || link.Kind != SpotifyLinkKind.Playlist) return null;
        var session = StreamingSessionStore.Load(StreamingProvider.Spotify);
        if (session is null || string.IsNullOrWhiteSpace(session.AccessToken)) return null;
        try
        {
            var json = await QueryPlaylistAsync(link.Id, session, limit: 1, cancellationToken).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(json) ? null : SpotifyCollectionParser.ParsePlaylistDetails(json);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The Spotify URIs of an album's tracks (its first 50), in album order. Empty when it cannot be read.</summary>
    internal static async Task<IReadOnlyList<string>> GetAlbumTrackUrisAsync(string albumId, StreamingSession session, CancellationToken cancellationToken)
    {
        var json = await QueryAlbumAsync(albumId, session, AlbumTrackLimit, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.ReadObject("data")?.ReadObject("albumUnion")?.ReadObject("tracksV2")?.ReadArray("items");
            return items is null
                ? Array.Empty<string>()
                : items.Select(item => item.ReadObject("track")?.ReadString("uri") ?? "")
                    .Where(SpotifyTrackUri.IsSpotifyTrack)
                    .ToArray();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>The web player's album response with its first <paramref name="limit"/> tracks; null when it cannot be read.</summary>
    internal static Task<string?> QueryAlbumAsync(string albumId, StreamingSession session, int limit, CancellationToken cancellationToken) =>
        SpotifyHomeProvider.QueryPathfinderAsync(
            "getAlbum",
            new Dictionary<string, object?>
            {
                ["uri"] = $"spotify:album:{albumId}",
                ["locale"] = "",
                ["offset"] = 0,
                ["limit"] = limit
            },
            session.AccessToken,
            SpotifyHomeProvider.CreateWebPlayerHeaders(session),
            throwOnUnauthorized: false,
            cancellationToken);

    /// <summary>The web player's track response, which names the track's album and artists; null when it cannot be read.</summary>
    internal static Task<string?> QueryTrackAsync(string trackId, StreamingSession session, CancellationToken cancellationToken) =>
        SpotifyHomeProvider.QueryPathfinderAsync(
            "getTrack",
            new Dictionary<string, object?> { ["uri"] = SpotifyTrackUri.Create(trackId) },
            session.AccessToken,
            SpotifyHomeProvider.CreateWebPlayerHeaders(session),
            throwOnUnauthorized: false,
            cancellationToken);

    private static Task<string?> QueryPlaylistAsync(string playlistId, StreamingSession session, int limit, CancellationToken cancellationToken) =>
        SpotifyHomeProvider.QueryPathfinderAsync(
            "fetchPlaylist",
            new Dictionary<string, object?>
            {
                ["uri"] = $"spotify:playlist:{playlistId}",
                ["offset"] = 0,
                ["limit"] = limit,
                ["enableWatchFeedEntrypoint"] = false
            },
            session.AccessToken,
            SpotifyHomeProvider.CreateWebPlayerHeaders(session),
            throwOnUnauthorized: false,
            cancellationToken);

    // Every track keeps the Spotify id that plays it in Spotify's own player; a track link names its one track.
    private static IReadOnlyList<MusicTrack> WithSpotifyIds(IReadOnlyList<MusicTrack> tracks, SpotifyLink link) =>
        tracks.Select(track => track.SpotifyId is not null ? track : track with
        {
            SpotifyId = SpotifyTrackUri.IsTrackId(track.TrackId) ? track.TrackId
                : SpotifyTrackUri.IdFromUri(track.TrackId)
                  ?? (link.Kind == SpotifyLinkKind.Track && tracks.Count == 1 ? link.Id : null)
        }).ToArray();

    private static async Task<IReadOnlyList<MusicTrack>> TryResolveViaApiAsync(SpotifyLink link, CancellationToken cancellationToken)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.Spotify);
        if (session is null || string.IsNullOrWhiteSpace(session.AccessToken) || session.IsExpired)
            return Array.Empty<MusicTrack>();

        try
        {
            switch (link.Kind)
            {
                case SpotifyLinkKind.Album:
                {
                    var json = await QueryAlbumAsync(link.Id, session, AlbumTrackLimit, cancellationToken).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(json)) return Array.Empty<MusicTrack>();
                    using var doc = JsonDocument.Parse(json);
                    var album = doc.RootElement.ReadObject("data")?.ReadObject("albumUnion");
                    if (album is not { } a) return Array.Empty<MusicTrack>();
                    var albumName = a.ReadString("name");
                    var artwork = ReadBestSourceUrl(a.ReadObject("coverArt"));
                    var items = a.ReadObject("tracksV2")?.ReadArray("items");
                    if (items is null) return Array.Empty<MusicTrack>();
                    return items
                        .Select(item => item.ReadObject("track"))
                        .Where(t => t is not null)
                        .Select(t => ParsePathfinderTrack(t!.Value, albumName, artwork))
                        .Where(t => t is not null)
                        .Select(t => t!)
                        .ToArray();
                }
                case SpotifyLinkKind.Playlist:
                {
                    var json = await QueryPlaylistAsync(link.Id, session, limit: 50, cancellationToken).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(json)) return Array.Empty<MusicTrack>();
                    using var doc = JsonDocument.Parse(json);
                    var items = doc.RootElement
                        .ReadObject("data")?
                        .ReadObject("playlistV2")?
                        .ReadObject("content")?
                        .ReadArray("items");
                    if (items is null) return Array.Empty<MusicTrack>();
                    return items
                        .Select(item => item.ReadObject("itemV2")?.ReadObject("data"))
                        .Where(t => t is not null)
                        .Select(t => ParsePathfinderTrack(t!.Value, null, null))
                        .Where(t => t is not null)
                        .Select(t => t!)
                        .ToArray();
                }
                default:
                    return Array.Empty<MusicTrack>();
            }
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<MusicTrack>();
        }
    }

    private static MusicTrack? ParsePathfinderTrack(JsonElement track, string? fallbackAlbum, string? fallbackArtwork)
    {
        var title = track.ReadString("name");
        if (string.IsNullOrWhiteSpace(title)) return null;

        var artistItems = track.ReadObject("artists")?.ReadArray("items");
        var artists = artistItems is null
            ? string.Empty
            : string.Join(", ", artistItems
                .Select(a => a.ReadObject("profile")?.ReadString("name") ?? string.Empty)
                .Where(n => !string.IsNullOrWhiteSpace(n)));

        var albumObj = track.ReadObject("albumOfTrack");
        var album = albumObj?.ReadString("name") ?? fallbackAlbum ?? string.Empty;
        var artwork = ReadBestSourceUrl(albumObj?.ReadObject("coverArt")) ?? fallbackArtwork;
        var durationMs = track.ReadObject("duration")?.ReadInt("totalMilliseconds") ?? 0;
        return new MusicTrack(title, artists, album, artwork, PreviewUrl: null, TimeSpan.FromMilliseconds(Math.Max(0, durationMs)))
        {
            SpotifyId = SpotifyTrackUri.IdFromUri(track.ReadString("uri"))
        };
    }

    private static string? ReadBestSourceUrl(JsonElement? imageContainer)
    {
        if (imageContainer is not { } container) return null;
        string? bestUrl = null;
        var bestWidth = -1;
        foreach (var source in container.ReadArray("sources"))
        {
            var url = source.ReadString("url");
            if (string.IsNullOrWhiteSpace(url)) continue;
            var width = source.ReadInt("width");
            if (bestUrl is null || width > bestWidth)
            {
                bestUrl = url;
                bestWidth = width;
            }
        }
        return bestUrl;
    }

    private static async Task<MusicTrack?> ReadOEmbedTrackAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            var endpoint = new Uri($"https://open.spotify.com/oembed?url={Uri.EscapeDataString(url)}");
            var json = await StreamingHttp.GetStringAsync(endpoint, 128 * 1024, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var title = root.ReadString("title");
            var thumbnail = root.ReadString("thumbnail_url");
            return string.IsNullOrWhiteSpace(title) ? null : new MusicTrack(title.Trim(), "", "", string.IsNullOrWhiteSpace(thumbnail) ? null : thumbnail, null, TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<MusicTrack>> EnrichWithAppleAsync(IReadOnlyList<MusicTrack> tracks, CancellationToken cancellationToken)
    {
        if (tracks.Count == 1)
        {
            var track = tracks[0];
            var apple = await AppleMusicResolver.FindTrackAsync(track.Title, track.Artist, cancellationToken).ConfigureAwait(false);
            return new[] { Merge(track, apple) };
        }

        var artist = tracks[0].Artist;
        var album = tracks[0].Album;
        if (!string.IsNullOrWhiteSpace(album))
        {
            var appleTracks = await AppleMusicResolver.SearchAlbumAsync(artist, album, cancellationToken).ConfigureAwait(false);
            var byTitle = appleTracks
                .GroupBy(track => YouTubeAlbumMatcher.Key(track.Title), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            return tracks.Select(track =>
                byTitle.TryGetValue(YouTubeAlbumMatcher.Key(track.Title), out var apple) ? Merge(track, apple) : track).ToArray();
        }

        // Playlists have no album to look up in one request, so resolve a bounded number in parallel.
        using var throttle = new SemaphoreSlim(8, 8);
        var tasks = tracks.Take(25).Select(async track =>
        {
            await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { return Merge(track, await AppleMusicResolver.FindTrackAsync(track.Title, track.Artist, cancellationToken).ConfigureAwait(false)); }
            finally { throttle.Release(); }
        });
        var enriched = await Task.WhenAll(tasks).ConfigureAwait(false);
        if (tracks.Count <= 25) return enriched;
        return enriched.Concat(tracks.Skip(25)).ToArray();
    }

    // Apple's metadata and artwork, with both services' ids: Spotify's own player plays the track, and the Apple
    // Music song is there when Spotify cannot play it here.
    private static MusicTrack Merge(MusicTrack source, MusicTrack? apple)
    {
        if (apple is null) return source;
        return new MusicTrack(
            string.IsNullOrWhiteSpace(apple.Title) ? source.Title : apple.Title,
            string.IsNullOrWhiteSpace(apple.Artist) ? source.Artist : apple.Artist,
            string.IsNullOrWhiteSpace(apple.Album) ? source.Album : apple.Album,
            apple.ArtworkUrl ?? source.ArtworkUrl,
            source.PreviewUrl ?? apple.PreviewUrl,
            apple.Duration > TimeSpan.Zero ? apple.Duration : source.Duration,
            source.TrackId)
        {
            AppleMusicId = apple.AppleMusicId,
            SpotifyId = source.SpotifyId
        };
    }
}
