using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Rise.Library.Native;

namespace Rise.App.Player;

internal static class StreamResolver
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

    internal static async Task<ResolvedStream> ResolveAsync(string url, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
            return new ResolvedStream(url, null);

        if (ResolutionCache.TryGetValue(url, out var cached) && cached.ExpiresAtUtc > DateTime.UtcNow)
            return cached.Value;

        // Shared by every caller, so a skip that cancels its wait leaves the request running for a preload.
        var task = InFlight.GetOrAdd(url, static key => ResolveUncachedAsync(key));
        try
        {
            var result = await task.WaitAsync(cancellationToken).ConfigureAwait(false);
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
            if (task.IsCompleted) InFlight.TryRemove(new KeyValuePair<string, Task<ResolvedStream>>(url, task));
        }
    }

    // The shared core decides what each URL needs; only the HTTP requests happen here.
    private static async Task<ResolvedStream> ResolveUncachedAsync(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return new ResolvedStream(url, null);

        switch (RiseStreams.Plan(url))
        {
            case StreamPlan.Passthrough:
            case StreamPlan.DirectMedia:
                return new ResolvedStream(url, null);
            case StreamPlan.Manifest:
                return new ResolvedStream(url, null, await CheckDrmAsync(uri).ConfigureAwait(false));
            case StreamPlan.SmoothManifest:
                return await FetchAsync(uri, inspect: false).ConfigureAwait(false);
            default:
                return await FetchAsync(uri, inspect: true).ConfigureAwait(false);
        }
    }

    // Fetches a manifest (inspect: false) or an unknown page (inspect: true) and works out what to open.
    private static async Task<ResolvedStream> FetchAsync(Uri uri, bool inspect)
    {
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new ResolvedStream(uri.AbsoluteUri, null, $"The stream URL returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}). The stream may be unavailable or expired.");

            var finalUri = response.RequestMessage?.RequestUri ?? uri;
            var kind = inspect ? RiseStreams.ResponseKind(response.Content.Headers.ContentType?.MediaType) : StreamResponseKind.Xml;
            switch (kind)
            {
                case StreamResponseKind.Xml:
                    var xml = await ReadBoundedAsync(response.Content, 2 * 1024 * 1024).ConfigureAwait(false);
                    if (!SmoothStreamingConverter.IsSmoothStreamingManifest(xml))
                        return new ResolvedStream(finalUri.AbsoluteUri, null);
                    if (SmoothStreamingConverter.HasDrmProtection(xml))
                        return new ResolvedStream(uri.AbsoluteUri, null, "This Smooth Streaming manifest uses DRM encryption, which libmpv cannot decrypt.");
                    return new ResolvedStream(SmoothStreamingConverter.ConvertToDashMpdFile(xml, finalUri), null);
                case StreamResponseKind.Html:
                    var html = await ReadBoundedAsync(response.Content, 1024 * 1024).ConfigureAwait(false);
                    return RiseStreams.ExtractMediaUrl(html, finalUri.AbsoluteUri) is { } extracted
                        ? new ResolvedStream(extracted, finalUri.AbsoluteUri)
                        : new ResolvedStream(uri.AbsoluteUri, null);
                default:
                    return new ResolvedStream(finalUri.AbsoluteUri, null);
            }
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
        catch (Exception) when (inspect)
        {
            // Pass the original URL to mpv and its yt-dlp hook when the page cannot be inspected.
            return new ResolvedStream(uri.AbsoluteUri, null);
        }
    }

    private static async Task<string?> CheckDrmAsync(Uri uri)
    {
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return $"The stream URL returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}). The stream may be unavailable or expired.";
            var text = await ReadBoundedAsync(response.Content, 512 * 1024).ConfigureAwait(false);
            return RiseStreams.HasDrm(text)
                ? "This stream is protected with Widevine, PlayReady, or FairPlay DRM. Encrypted DRM streams cannot be decrypted without a licensed CDM."
                : null;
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
    }

    private static async Task<string> ReadBoundedAsync(HttpContent content, int maxChars)
    {
        await using var stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        var buffer = new char[Math.Min(maxChars, 65536)];
        var text = new StringBuilder();
        while (text.Length < maxChars)
        {
            var read = await reader.ReadAsync(buffer, 0, Math.Min(buffer.Length, maxChars - text.Length)).ConfigureAwait(false);
            if (read <= 0) break;
            text.Append(buffer, 0, read);
        }
        return text.ToString();
    }
}
