using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Rise.App.Player.Services;

// Disk locations for cached artwork and thumbnails, and the means to clear them.
internal static class ArtworkCache
{
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RiseMediaPlayer");

    internal static string ArtistFolder { get; } = Path.Combine(Root, "artwork", "artists");

    internal static string AlbumFolder { get; } = Path.Combine(Root, "artwork");

    internal static string VideoThumbnailFolder { get; } = Path.Combine(Root, "thumbnails");

    // Images are only kept between sessions when caching is on. Otherwise they go in a temp folder that is cleared at startup.
    private static readonly string TransientFolder = Path.Combine(Path.GetTempPath(), "RiseMediaPlayer", "artwork-transient");

    // Returns the folder to write an image into, depending on whether caching is on.
    internal static string FolderFor(string cacheFolder, bool cachingEnabled) =>
        cachingEnabled ? cacheFolder : TransientFolder;

    // Stable file name for artwork taken from a media file. Changes when the file is rewritten, so stale art is not reused.
    internal static string MediaFileKey(string mediaPath)
    {
        var lastWrite = File.GetLastWriteTimeUtc(mediaPath);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{mediaPath}|{lastWrite.Ticks}"));
        return Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }

    // Writes image bytes atomically (temp file, then move) so a reader never sees a half-written file, and returns its URI.
    internal static async Task<Uri> StoreImageAsync(string folder, string fileName, byte[] bytes)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, fileName + ".img");
        var tempPath = path + ".tmp";
        await File.WriteAllBytesAsync(tempPath, bytes).ConfigureAwait(false);
        File.Move(tempPath, path, overwrite: true);
        return new Uri(path);
    }

    // Deletes cached artist images.
    internal static void ClearArtists() => DeleteFolder(ArtistFolder);

    // Album art is written directly into the artwork folder, so only the .img files there are removed.
    internal static void ClearAlbums()
    {
        if (!Directory.Exists(AlbumFolder)) return;
        foreach (var file in Directory.EnumerateFiles(AlbumFolder, "*.img"))
        {
            TryDelete(file);
        }
    }

    internal static void ClearVideoThumbnails() => DeleteFolder(VideoThumbnailFolder);

    // Removes leftover images from a session with caching off.
    internal static void ClearTransient() => DeleteFolder(TransientFolder);

    private static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}
