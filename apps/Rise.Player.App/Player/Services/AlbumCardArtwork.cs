using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player.Services;

// Loads album covers the way Screenbox does: embedded art, then a sibling cover file, cached to disk and returned as a URI.
internal static class AlbumCardArtwork
{
    private static readonly string[] CoverFileNames = ["cover", "folder", "albumart", "album", "front"];
    private static readonly string[] CoverExtensions = [".jpg", ".jpeg", ".png", ".bmp", ".webp"];

    private static readonly string CacheFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiseMediaPlayer",
        "artwork");

    private static readonly Dictionary<string, Task<Uri?>> Cache = new();

    internal static void ClearMemory()
    {
        lock (Cache) Cache.Clear();
    }

    // Keyed on the album's first track path, so two albums that share a title and track count do not share art.
    public static Task<Uri?> LoadAsync(LibraryHubEntry album, bool cacheToDisk)
    {
        var key = album.Paths[0];
        if (MediaSource.IsDisc(key)) key += "|" + AudioCdRegistry.GetCacheKey(key, cacheToDisk);
        lock (Cache)
        {
            if (!Cache.TryGetValue(key, out var task))
            {
                task = FindFirstArtUriAsync(album.Paths, cacheToDisk);
                Cache[key] = task;
                // Failed lookups are dropped so a later view can retry once the cover appears on disk.
                _ = task.ContinueWith(t => { if (t.IsCompletedSuccessfully && t.Result is null) RemoveIfCurrent(key, t); }, TaskScheduler.Default);
            }
            return task;
        }
    }

    private static void RemoveIfCurrent(string key, Task<Uri?> task)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var current) && current == task) Cache.Remove(key);
        }
    }

    // Art for a single song, used by list rows. Shares the on-disk cache with album covers.
    public static Task<Uri?> LoadForPathAsync(string mediaPath, bool cacheToDisk) => GetArtworkUriAsync(mediaPath, cacheToDisk);

    private static async Task<Uri?> FindFirstArtUriAsync(IReadOnlyList<string> paths, bool cacheToDisk)
    {
        foreach (var path in paths)
        {
            var uri = await GetArtworkUriAsync(path, cacheToDisk);
            if (uri is not null) return uri;
        }
        return null;
    }

    // Reading files takes longer than there is between two frames, so it is never done on the thread that asks. A list that
    // is scrolled fast asks for many covers at once, and reading all of those together would hold up the first ones.
    private static readonly SemaphoreSlim Readers = new(3);

    private static async Task<Uri?> GetArtworkUriAsync(string mediaPath, bool cacheToDisk)
    {
        // Apple Music and Spotify songs are online without being streams.
        if (MediaSource.IsOnline(mediaPath))
            return Uri.TryCreate(StreamingLibraryStore.CoverOf(mediaPath), UriKind.Absolute, out var cover) ? cover : null;
        if (MediaSource.IsDisc(mediaPath))
            return await AudioCdRegistry.LoadArtworkUriAsync(mediaPath, cacheToDisk).ConfigureAwait(false);
        await Readers.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ReadArtwork(mediaPath, cacheToDisk)).ConfigureAwait(false);
        }
        finally
        {
            Readers.Release();
        }
    }

    private static Uri? ReadArtwork(string mediaPath, bool cacheToDisk)
    {
        if (!File.Exists(mediaPath)) return null;

        try
        {
            var folder = ArtworkCache.FolderFor(CacheFolder, cacheToDisk);
            var key = CoreFiles.MediaKey(mediaPath);
            var cachedPath = Path.Combine(folder, key + ".img");
            if (File.Exists(cachedPath)) return new Uri(cachedPath);

            var artwork = ReadEmbeddedArtwork(mediaPath) ?? ReadSiblingArtwork(mediaPath);
            if (artwork is null || artwork.Length == 0) return null;

            return new Uri(CoreFiles.KeepPicture(folder, key, artwork));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    private static byte[]? ReadEmbeddedArtwork(string mediaPath) =>
        Rise.Library.Native.RiseMedia.TryReadTags(mediaPath, includeArtwork: true, out var tags)
            ? tags.Artwork
            : null;

    private static byte[]? ReadSiblingArtwork(string mediaPath)
    {
        var directory = Path.GetDirectoryName(mediaPath);
        if (string.IsNullOrEmpty(directory)) return null;

        foreach (var name in CoverFileNames)
        {
            foreach (var extension in CoverExtensions)
            {
                var candidate = Path.Combine(directory, name + extension);
                if (File.Exists(candidate)) return File.ReadAllBytes(candidate);
            }
        }
        return null;
    }
}
