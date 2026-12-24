using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed record AudioCdTrack(int Number, string Title, string Artist, TimeSpan Duration, string Path);

public sealed record AudioCdDisc(string Device, string DiscId, string Title, string Artist, string Genre, uint Year,
    IReadOnlyList<AudioCdTrack> Tracks, byte[]? Artwork);

internal sealed record AudioCdTrackMetadata(string Device, string DiscId, string Title, string Artist, string Album, byte[]? Artwork, TimeSpan Duration);

// Holds the current disc's track metadata so queue rows, playback properties and artwork lookups share one source.
internal static class AudioCdRegistry
{
    private static readonly ConcurrentDictionary<string, AudioCdTrackMetadata> Tracks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Task<Uri?>> ArtworkUris = new(StringComparer.OrdinalIgnoreCase);

    internal static void Register(AudioCdDisc disc)
    {
        foreach (var track in disc.Tracks)
        {
            Tracks[track.Path] = new AudioCdTrackMetadata(disc.Device, disc.DiscId, track.Title, track.Artist,
                disc.Title, disc.Artwork, track.Duration);
        }
    }

    internal static bool TryGetTrack(string path, out AudioCdTrackMetadata metadata) =>
        Tracks.TryGetValue(path, out metadata!);

    internal static string GetCacheKey(string path, bool cacheToDisk)
    {
        if (!TryGetTrack(path, out var metadata)) return path;
        return $"{Identity(metadata)}|{cacheToDisk}";
    }

    internal static Task<Uri?> LoadArtworkUriAsync(string path, bool cacheToDisk)
    {
        if (!TryGetTrack(path, out var metadata) || metadata.Artwork is not { Length: > 0 } artwork)
            return Task.FromResult<Uri?>(null);

        var key = GetCacheKey(path, cacheToDisk);
        return ArtworkUris.GetOrAdd(key, _ => StoreArtworkAsync(metadata, artwork, cacheToDisk));
    }

    private static async Task<Uri?> StoreArtworkAsync(AudioCdTrackMetadata metadata, byte[] artwork, bool cacheToDisk)
    {
        try
        {
            var folder = ArtworkCache.FolderFor(ArtworkCache.AlbumFolder, cacheToDisk);
            return new Uri(await Task.Run(() => CoreFiles.KeepPicture(folder, "cd-" + Identity(metadata), artwork)).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    // Stable key for the disc, used for artwork file names. Falls back to the drive and album when no disc ID exists.
    private static string Identity(AudioCdTrackMetadata metadata) =>
        metadata.DiscId.Length > 0
            ? metadata.DiscId
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(metadata.Device + "|" + metadata.Album)))[..16];
}
