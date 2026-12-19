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

            var enriched = await EnrichWithAppleAsync(tracks, cancellationToken).ConfigureAwait(false);
            return MusicCollection.Success(enriched);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return MusicCollection.Failure("Couldn't reach Spotify to read this link.");
        }
    }

    private static async Task<IReadOnlyList<MusicTrack>> TryResolveViaApiAsync(SpotifyLink link, CancellationToken cancellationToken)
    {
        var session = StreamingSessionStore.Load(StreamingProvider.Spotify);
        if (session is null || string.IsNullOrWhiteSpace(session.AccessToken) || session.IsExpired)
            return Array.Empty<MusicTrack>();

        var headers = SpotifyHomeProvider.CreateWebPlayerHeaders(session);

        try
        {
            switch (link.Kind)
            {
                case SpotifyLinkKind.Album:
                {
                    var json = await SpotifyHomeProvider.QueryPathfinderAsync(
                        "getAlbum",
                        new Dictionary<string, object?>
                        {
                            ["uri"] = $"spotify:album:{link.Id}",
                            ["locale"] = "",
                            ["offset"] = 0,
                            ["limit"] = 50
                        },
                        session.AccessToken,
                        headers,
                        throwOnUnauthorized: false,
                        cancellationToken).ConfigureAwait(false);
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
                    var json = await SpotifyHomeProvider.QueryPathfinderAsync(
                        "fetchPlaylist",
                        new Dictionary<string, object?>
                        {
                            ["uri"] = $"spotify:playlist:{link.Id}",
                            ["offset"] = 0,
                            ["limit"] = 50,
                            ["enableWatchFeedEntrypoint"] = false
                        },
                        session.AccessToken,
                        headers,
                        throwOnUnauthorized: false,
                        cancellationToken).ConfigureAwait(false);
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
        return new MusicTrack(title, artists, album, artwork, PreviewUrl: null, TimeSpan.FromMilliseconds(Math.Max(0, durationMs)));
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

    private static MusicTrack Merge(MusicTrack source, MusicTrack? apple)
    {
        if (apple is null) return source;
        return new MusicTrack(
            string.IsNullOrWhiteSpace(apple.Title) ? source.Title : apple.Title,
            string.IsNullOrWhiteSpace(apple.Artist) ? source.Artist : apple.Artist,
            string.IsNullOrWhiteSpace(apple.Album) ? source.Album : apple.Album,
            apple.ArtworkUrl ?? source.ArtworkUrl,
            source.PreviewUrl ?? apple.PreviewUrl,
            apple.Duration > TimeSpan.Zero ? apple.Duration : source.Duration);
    }
}
