using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Rise.App.Player;

internal static partial class StreamResolver
{
    private static HttpClient Http => StreamingHttp.Shared;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);
    private const int MaxCacheEntries = 256;

    private readonly record struct CacheEntry(ResolvedStream Value, DateTime ExpiresAtUtc);
    private static readonly ConcurrentDictionary<string, CacheEntry> ResolutionCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<ResolvedStream>> InFlight = new(StringComparer.OrdinalIgnoreCase);

    internal readonly record struct ResolvedStream(string MediaUrl, string? RefererUrl, string? Error = null);

    internal static void Preload(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !MediaSource.IsStream(url)) return;
        _ = Task.Run(async () =>
        {
            try { await ResolveAsync(url).ConfigureAwait(false); }
            catch { /* Preload is best-effort. */ }
        });
    }

    internal static async Task<ResolvedStream> ResolveAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return new ResolvedStream(url, null);

        if (ResolutionCache.TryGetValue(url, out var cached) && cached.ExpiresAtUtc > DateTime.UtcNow)
            return cached.Value;

        var task = InFlight.GetOrAdd(url, static key => ResolveUncachedAsync(key));
        try
        {
            var result = await task.ConfigureAwait(false);
            if (result.Error is null)
            {
                if (ResolutionCache.Count >= MaxCacheEntries)
                    ResolutionCache.Clear();
                ResolutionCache[url] = new CacheEntry(result, DateTime.UtcNow + CacheTtl);
            }
            return result;
        }
        finally
        {
            InFlight.TryRemove(new KeyValuePair<string, Task<ResolvedStream>>(url, task));
        }
    }

    private static async Task<ResolvedStream> ResolveUncachedAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return new ResolvedStream(url, null);

        // YouTube watch URLs and direct googlevideo.com URLs should be passed straight to libmpv/ytdl_hook
        // so yt-dlp's exact client headers and fallback formats are preserved.
        if (MediaSource.IsYouTube(url) || uri.Host.EndsWith("googlevideo.com", StringComparison.OrdinalIgnoreCase))
            return new ResolvedStream(url, null);

        if (LooksLikeSmoothStreaming(uri.AbsolutePath))
            return await ResolveManifestOrSmoothAsync(uri).ConfigureAwait(false);

        if (LooksLikeDirectMedia(uri.AbsolutePath))
        {
            if (uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
                uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase))
            {
                var err = await CheckDrmAsync(uri).ConfigureAwait(false);
                if (err != null) return new ResolvedStream(url, null, err);
            }
            return new ResolvedStream(url, null);
        }

        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new ResolvedStream(url, null, $"The stream URL returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}). The stream may be unavailable or expired.");

            var finalUri = response.RequestMessage?.RequestUri ?? uri;
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (mediaType.Contains("xml", StringComparison.OrdinalIgnoreCase) ||
                mediaType.Contains("sstr", StringComparison.OrdinalIgnoreCase))
            {
                var xml = await ReadBoundedHtmlAsync(response.Content, 2 * 1024 * 1024).ConfigureAwait(false);
                if (SmoothStreamingConverter.IsSmoothStreamingManifest(xml))
                {
                    if (SmoothStreamingConverter.HasDrmProtection(xml))
                        return new ResolvedStream(url, null, "This Smooth Streaming manifest uses DRM encryption, which libmpv cannot decrypt.");
                    var mpdPath = SmoothStreamingConverter.ConvertToDashMpdFile(xml, finalUri);
                    return new ResolvedStream(mpdPath, null);
                }
                return new ResolvedStream(finalUri.AbsoluteUri, null);
            }

            if (!mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                !mediaType.Contains("xhtml", StringComparison.OrdinalIgnoreCase))
                return new ResolvedStream(finalUri.AbsoluteUri, null);

            var html = await ReadBoundedHtmlAsync(response.Content, 1024 * 1024).ConfigureAwait(false);
            var extracted = ExtractBestMediaUrl(html, finalUri);
            if (!string.IsNullOrEmpty(extracted))
                return new ResolvedStream(extracted, finalUri.AbsoluteUri);
        }
        catch (HttpRequestException ex)
        {
            return new ResolvedStream(url, null, $"Unable to reach '{uri.Host}': {ex.Message}");
        }
        catch (IOException ex)
        {
            return new ResolvedStream(url, null, $"Connection to '{uri.Host}' was interrupted: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return new ResolvedStream(url, null, $"Timed out connecting to '{uri.Host}'.");
        }
        catch
        {
            // Fall back to passing the original URL to mpv/ytdl if direct HTTP inspection fails.
        }

        return new ResolvedStream(url, null);
    }

    private static async Task<ResolvedStream> ResolveManifestOrSmoothAsync(Uri uri)
    {
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new ResolvedStream(uri.AbsoluteUri, null, $"The stream URL returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}). The stream may be unavailable or expired.");
            var finalUri = response.RequestMessage?.RequestUri ?? uri;
            var xml = await ReadBoundedHtmlAsync(response.Content, 2 * 1024 * 1024).ConfigureAwait(false);
            if (SmoothStreamingConverter.IsSmoothStreamingManifest(xml))
            {
                if (SmoothStreamingConverter.HasDrmProtection(xml))
                    return new ResolvedStream(uri.AbsoluteUri, null, "This Smooth Streaming manifest uses DRM encryption, which libmpv cannot decrypt.");
                var mpdPath = SmoothStreamingConverter.ConvertToDashMpdFile(xml, finalUri);
                return new ResolvedStream(mpdPath, null);
            }
            return new ResolvedStream(finalUri.AbsoluteUri, null);
        }
        catch (HttpRequestException ex)
        {
            return new ResolvedStream(uri.AbsoluteUri, null, $"Unable to reach '{uri.Host}': {ex.Message}");
        }
        catch (IOException ex)
        {
            return new ResolvedStream(uri.AbsoluteUri, null, $"Connection to '{uri.Host}' was interrupted: {ex.Message}");
        }
        catch (TaskCanceledException)
        {
            return new ResolvedStream(uri.AbsoluteUri, null, $"Timed out connecting to '{uri.Host}'.");
        }
    }

    private static async Task<string?> CheckDrmAsync(Uri uri)
    {
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return $"The stream URL returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}). The stream may be unavailable or expired.";
            var text = await ReadBoundedHtmlAsync(response.Content, 512 * 1024).ConfigureAwait(false);
            var hasProprietaryDrm =
                text.Contains("edef8ba9-79d6-4ace-a3c8-27dcd51d21ed", StringComparison.OrdinalIgnoreCase) || // Widevine
                text.Contains("9a04f079-9840-4286-ab92-e65be0885f95", StringComparison.OrdinalIgnoreCase) || // PlayReady
                text.Contains("com.apple.streamingkeydelivery", StringComparison.OrdinalIgnoreCase) ||       // FairPlay
                text.Contains("METHOD=SAMPLE-AES", StringComparison.OrdinalIgnoreCase);
            if (hasProprietaryDrm)
                return "This stream is protected with Widevine, PlayReady, or FairPlay DRM. Encrypted DRM streams cannot be decrypted without a licensed CDM.";
        }
        catch (HttpRequestException ex)
        {
            return $"Unable to reach '{uri.Host}': {ex.Message}";
        }
        catch (IOException ex)
        {
            return $"Connection to '{uri.Host}' was interrupted: {ex.Message}";
        }
        catch (TaskCanceledException)
        {
            return $"Timed out connecting to '{uri.Host}'.";
        }
        catch (Exception ex)
        {
            return $"Unable to check the stream at '{uri.Host}': {ex.Message}";
        }
        return null;
    }

    private static bool LooksLikeSmoothStreaming(string path) =>
        path.EndsWith("/Manifest", StringComparison.OrdinalIgnoreCase) ||
        path.Contains(".ism/Manifest", StringComparison.OrdinalIgnoreCase);

    private static async Task<string> ReadBoundedHtmlAsync(HttpContent content, int maxBytes)
    {
        await using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var buffer = new char[Math.Min(maxBytes, 65536)];
        var total = 0;
        var sb = new System.Text.StringBuilder();
        while (total < maxBytes)
        {
            var read = await reader.ReadAsync(buffer, 0, Math.Min(buffer.Length, maxBytes - total)).ConfigureAwait(false);
            if (read <= 0) break;
            sb.Append(buffer, 0, read);
            total += read;
        }
        return sb.ToString();
    }

    private static string? ExtractBestMediaUrl(string html, Uri baseUri)
    {
        var candidates = new List<(int Priority, string Url)>();

        foreach (Match m in LiveManifestRegex().Matches(html))
            AddCandidate(candidates, 0, m.Value, baseUri);

        foreach (Match m in VideoSourceTagRegex().Matches(html))
            AddCandidate(candidates, 1, m.Groups["url"].Value, baseUri);

        foreach (Match m in MetaVideoRegex().Matches(html))
            AddCandidate(candidates, 2, m.Groups["url"].Value, baseUri);

        foreach (Match m in DirectVideoFileRegex().Matches(html))
            AddCandidate(candidates, 3, m.Value, baseUri);

        if (candidates.Count == 0) return null;
        candidates.Sort((a, b) => a.Priority.CompareTo(b.Priority));
        return candidates[0].Url;
    }

    private static void AddCandidate(List<(int Priority, string Url)> candidates, int priority, string raw, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        var decoded = System.Net.WebUtility.HtmlDecode(raw.Trim().Replace("\\/", "/"));
        if (decoded.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
            decoded.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return;

        if (Uri.TryCreate(baseUri, decoded, out var resolved) &&
            resolved.Scheme is "http" or "https")
        {
            candidates.Add((priority, resolved.AbsoluteUri));
        }
    }

    private static bool LooksLikeDirectMedia(string path) =>
        path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".m4b", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".m4v", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".aac", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".opus", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"https?://[^\s""'<>\\]+\.(?:m3u8|mpd)(?:\?[^\s""'<>\\]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex LiveManifestRegex();

    [GeneratedRegex(@"<(?:video|source)\b[^>]*\bsrc\s*=\s*[""'](?<url>[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex VideoSourceTagRegex();

    [GeneratedRegex(@"<meta\b[^>]*(?:property|name)\s*=\s*[""'](?:og:video(?::secure_url|:url)?|twitter:player:stream)[""'][^>]*\bcontent\s*=\s*[""'](?<url>[^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex MetaVideoRegex();

    [GeneratedRegex(@"https?://[^\s""'<>\\]+\.(?:mp4|webm|m4v|ts|ogg)(?:\?[^\s""'<>\\]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex DirectVideoFileRegex();
}
