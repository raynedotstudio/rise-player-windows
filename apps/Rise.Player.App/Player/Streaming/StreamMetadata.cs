using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>
/// Supplies title, artist, album and cover for streamed tracks. Apple Music is the preferred source;
/// YouTube oEmbed and yt-dlp fill in the rest. Results are cached per URL.
/// </summary>
internal static class StreamMetadata
{
    private static readonly SessionLookupCache<RemoteTrackInfo> Cache = new(capacity: 4096);

    internal static Task<RemoteTrackInfo?> ResolveAsync(string url, CancellationToken cancellationToken = default) =>
        MediaSource.IsYouTube(url)
            ? Cache.GetOrAddAsync(url, () => ResolveCoreAsync(url), cancellationToken)
            : Task.FromResult<RemoteTrackInfo?>(null);

    private static async Task<RemoteTrackInfo?> ResolveCoreAsync(string url)
    {
        // oEmbed is a tiny JSON request and answers in a fraction of the time of a yt-dlp metadata extraction.
        var quick = await TryYouTubeOEmbedAsync(url).ConfigureAwait(false);
        if (quick is { } parsed && !string.IsNullOrWhiteSpace(parsed.Title))
        {
            var apple = await AppleMusicResolver.FindTrackAsync(parsed.Title, parsed.Artist).ConfigureAwait(false);
            if (apple is not null)
                return new RemoteTrackInfo(apple.Title, apple.Artist, apple.Album, apple.ArtworkUrl ?? parsed.Thumbnail);
            if (!string.IsNullOrWhiteSpace(parsed.Artist))
                return new RemoteTrackInfo(parsed.Title, parsed.Artist, "", parsed.Thumbnail);
        }

        var fallback = await YtDlp.MusicMetadataAsync(url).ConfigureAwait(false);
        if (fallback is null) return null;
        var matched = await AppleMusicResolver.FindTrackAsync(fallback.Title, fallback.Artist).ConfigureAwait(false);
        return matched is null
            ? fallback
            : new RemoteTrackInfo(matched.Title, matched.Artist, matched.Album, matched.ArtworkUrl ?? fallback.ArtworkUrl);
    }

    private static async Task<(string Title, string Artist, string? Thumbnail)?> TryYouTubeOEmbedAsync(string url)
    {
        try
        {
            var endpoint = new Uri($"https://www.youtube.com/oembed?url={Uri.EscapeDataString(url)}&format=json");
            var json = await StreamingHttp.GetStringAsync(endpoint, 64 * 1024).ConfigureAwait(false);
            var parsed = YouTubeTrackParser.ParseOEmbed(json);
            return string.IsNullOrWhiteSpace(parsed.Title) ? null : parsed;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return null;
        }
    }
}
