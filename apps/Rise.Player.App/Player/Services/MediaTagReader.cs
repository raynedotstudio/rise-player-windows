using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using Rise.Library.Native;

namespace Rise.App.Player.Services;

internal readonly record struct MediaTags(string Title, string Artist, string Album, byte[]? Artwork, TimeSpan Duration = default);

/// <summary>
/// Reads and caches the tags shown on queue rows using the native Rust tag parser.
/// </summary>
internal static class MediaTagReader
{
    private const int MaxEntries = 4096;
    private static readonly ConcurrentDictionary<string, MediaTags> Cache = new(StringComparer.OrdinalIgnoreCase);

    // The songs of an album usually carry the same cover, which is kept once and shared between them.
    private static readonly ConcurrentDictionary<string, byte[]> Artworks = new(StringComparer.Ordinal);

    internal static bool TryGetCached(string path, out MediaTags tags) => Cache.TryGetValue(path, out tags);

    /// <summary>Has the next read come from the file, which was edited.</summary>
    internal static void Forget(string path) => Cache.TryRemove(path, out _);

    internal static MediaTags Read(string path)
    {
        if (Cache.TryGetValue(path, out var cached)) return cached;
        if (!File.Exists(path)) return new MediaTags(MediaSource.DisplayName(path), string.Empty, string.Empty, null);
        var tags = ReadCore(path);
        if (Cache.Count >= MaxEntries)
        {
            Cache.Clear();
            Artworks.Clear();
        }
        Cache[path] = tags;
        return tags;
    }

    private static MediaTags ReadCore(string path)
    {
        var fallbackTitle = MediaSource.DisplayName(path);
        if (RiseMedia.TryReadTags(path, includeArtwork: true, out var nativeTags))
        {
            return new MediaTags(
                string.IsNullOrWhiteSpace(nativeTags.Title) ? fallbackTitle : nativeTags.Title,
                nativeTags.Artist ?? string.Empty,
                nativeTags.Album ?? string.Empty,
                Shared(nativeTags.Artwork),
                nativeTags.Duration);
        }

        return new MediaTags(fallbackTitle, string.Empty, string.Empty, null);
    }

    private static byte[]? Shared(byte[]? artwork) =>
        artwork is { Length: > 0 } ? Artworks.GetOrAdd(Convert.ToHexString(SHA256.HashData(artwork)), artwork) : artwork;
}
