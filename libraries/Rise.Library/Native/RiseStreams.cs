using System;
using System.Runtime.InteropServices;
using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>What to do with a stream URL before the engine opens it.</summary>
public enum StreamPlan
{
    /// <summary>Open as is: not HTTP, or a YouTube link the engine's yt-dlp hook understands.</summary>
    Passthrough = 0,
    /// <summary>Fetch the Smooth Streaming manifest, check it for DRM and convert it to DASH.</summary>
    SmoothManifest = 1,
    /// <summary>An HLS or DASH manifest: check it for DRM, then open it.</summary>
    Manifest = 2,
    /// <summary>A media file: open it directly.</summary>
    DirectMedia = 3,
    /// <summary>Fetch it and classify the response with <see cref="RiseStreams.ResponseKind"/>.</summary>
    Inspect = 4,
}

/// <summary>How a fetched stream response should be read.</summary>
public enum StreamResponseKind
{
    /// <summary>XML, possibly a Smooth Streaming manifest.</summary>
    Xml = 0,
    /// <summary>A web page: find its media with <see cref="RiseStreams.ExtractMediaUrl"/>.</summary>
    Html = 1,
    /// <summary>Anything else: open the final URL.</summary>
    Media = 2,
}

/// <summary>Rules for opening stream URLs. The caller does the HTTP requests.</summary>
public static class RiseStreams
{
    public static StreamPlan Plan(string url)
    {
        Check(RiseNative.rise_stream_plan(url, out var plan));
        return plan;
    }

    public static StreamResponseKind ResponseKind(string? mediaType)
    {
        Check(RiseNative.rise_stream_response_kind(mediaType ?? string.Empty, out var kind));
        return kind;
    }

    /// <summary>Whether a manifest uses Widevine, PlayReady, FairPlay or HLS sample encryption.</summary>
    public static bool HasDrm(string manifest)
    {
        Check(RiseNative.rise_stream_has_drm(manifest, out var drm));
        return drm;
    }

    /// <summary>The best media URL in a web page, resolved against <paramref name="baseUrl"/>, or null.</summary>
    public static string? ExtractMediaUrl(string html, string baseUrl)
    {
        Check(RiseNative.rise_stream_extract_media_url(html, baseUrl, out var url));
        var text = TakeString(url);
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Until when a signed stream URL (such as a googlevideo.com one) can be reused: its own
    /// expiry less a safety margin, or two hours when it does not say.
    /// </summary>
    public static DateTimeOffset UsableUntil(string url, DateTimeOffset now)
    {
        Check(RiseNative.rise_stream_url_usable_until(url, now.ToUnixTimeSeconds(), out var until));
        return DateTimeOffset.FromUnixTimeSeconds(until);
    }
}

internal sealed class ResolutionCacheHandle : SafeHandle
{
    public ResolutionCacheHandle() : base(0, ownsHandle: true) { }

    public override bool IsInvalid => handle == 0;

    protected override bool ReleaseHandle()
    {
        RiseNative.rise_resolution_cache_close(handle);
        return true;
    }
}

/// <summary>
/// A persistent map from catalogue tracks to the YouTube video that plays them, so a track
/// played before starts without a search. Matching ignores case and surrounding spaces.
/// Thread-safe.
/// </summary>
public sealed class RiseResolutionCache : IDisposable
{
    private readonly ResolutionCacheHandle _handle;

    private RiseResolutionCache(ResolutionCacheHandle handle) => _handle = handle;

    /// <summary>Opens the cache file; a missing or damaged one gives an empty cache.</summary>
    /// <exception cref="RiseCoreException">The folder could not be created.</exception>
    public static RiseResolutionCache Open(string path)
    {
        Check(RiseNative.rise_resolution_cache_open(path, out var raw));
        var handle = new ResolutionCacheHandle();
        Marshal.InitHandle(handle, raw);
        return new RiseResolutionCache(handle);
    }

    /// <summary>The remembered video id, or null.</summary>
    public string? Get(string title, string? artist, string? album, TimeSpan duration)
    {
        Check(RiseNative.rise_resolution_cache_get(_handle, title, artist, album, Seconds(duration), Now(), out var id));
        var text = TakeString(id);
        return text.Length == 0 ? null : text;
    }

    /// <exception cref="RiseCoreException">The id is malformed, or the file could not be written.</exception>
    public void Put(string title, string? artist, string? album, TimeSpan duration, string videoId) =>
        Check(RiseNative.rise_resolution_cache_put(_handle, title, artist, album, Seconds(duration), videoId, Now()));

    /// <summary>Forgets a match that no longer plays.</summary>
    public void Remove(string title, string? artist, string? album, TimeSpan duration) =>
        Check(RiseNative.rise_resolution_cache_remove(_handle, title, artist, album, Seconds(duration)));

    public void Dispose() => _handle.Dispose();

    private static long Seconds(TimeSpan duration) => (long)duration.TotalSeconds;

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}
