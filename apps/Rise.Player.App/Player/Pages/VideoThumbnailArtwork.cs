using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Gets video thumbnails from the Windows thumbnail provider, cached to disk and returned as a URI.
internal static class VideoThumbnailArtwork
{
    private static readonly string CacheFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiseMediaPlayer",
        "thumbnails");

    private static readonly Dictionary<string, Task<Uri?>> Cache = new();

    // Limits simultaneous thumbnail requests so many realised cards don't swamp the thumbnail provider.
    private static readonly SemaphoreSlim ThumbnailGate = new(3, 3);

    internal static void ClearMemory()
    {
        lock (Cache) Cache.Clear();
    }

    public static Task<Uri?> LoadAsync(LibraryHubEntry video, bool cacheToDisk) =>
        LoadAsync(video.Paths.Count > 0 ? video.Paths[0] : null, cacheToDisk);

    public static Task<Uri?> LoadAsync(string? path, bool cacheToDisk)
    {
        if (path is null) return Task.FromResult<Uri?>(null);

        lock (Cache)
        {
            if (!Cache.TryGetValue(path, out var task))
            {
                task = GetThumbnailUriAsync(path, cacheToDisk);
                Cache[path] = task;
            }
            return task;
        }
    }

    private static async Task<Uri?> GetThumbnailUriAsync(string path, bool cacheToDisk)
    {
        try
        {
            if (!File.Exists(path)) return null;

            var folder = ArtworkCache.FolderFor(CacheFolder, cacheToDisk);
            var key = CoreFiles.MediaKey(path);
            var cachedPath = Path.Combine(folder, key + ".img");
            if (File.Exists(cachedPath)) return new Uri(cachedPath);

            var file = await StorageFile.GetFileFromPathAsync(path);
            var buffer = await TryReadThumbnailAsync(file);
            if (buffer is null) return null;

            return new Uri(await Task.Run(() => CoreFiles.KeepPicture(folder, key, buffer)).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    // The thumbnail provider can return E_PENDING (0x8000000A) while it is still generating, so retry a few times.
    private static async Task<byte[]?> TryReadThumbnailAsync(StorageFile file)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await ThumbnailGate.WaitAsync();
            try
            {
                return await ReadThumbnailOnceAsync(file);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                if (attempt == 4) return null;
            }
            finally
            {
                ThumbnailGate.Release();
            }

            // Back off outside the gate so other cards can use the slot while this one waits.
            await Task.Delay(500 * (attempt + 1));
        }
        return null;
    }

    private static async Task<byte[]?> ReadThumbnailOnceAsync(StorageFile file)
    {
        using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 256, ThumbnailOptions.UseCurrentScale);
        if (thumbnail is null || thumbnail.Size == 0 || thumbnail.Type != ThumbnailType.Image) return null;

        var buffer = new byte[thumbnail.Size];
        using var stream = thumbnail.AsStreamForRead();
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read));
            if (n == 0) break;
            read += n;
        }
        return buffer;
    }
}
