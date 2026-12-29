using System;
using System.IO;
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

    /// <summary>Small copies of covers from anywhere, for the places that show them small.</summary>
    internal static string SmallFolder { get; } = Path.Combine(AlbumFolder, "small");

    internal static string VideoThumbnailFolder { get; } = Path.Combine(Root, "thumbnails");

    // Images are only kept between sessions when caching is on. Otherwise they go in a temp folder that is cleared at startup.
    private static readonly string TransientFolder = Path.Combine(Path.GetTempPath(), "RiseMediaPlayer", "artwork-transient");

    // Returns the folder to write an image into, depending on whether caching is on.
    internal static string FolderFor(string cacheFolder, bool cachingEnabled) =>
        cachingEnabled ? cacheFolder : TransientFolder;

    // Deletes cached artist images.
    internal static void ClearArtists()
    {
        DeleteFolder(ArtistFolder);
        DeleteFolder(SmallFolder);
    }

    // Album art is written directly into the artwork folder, so only the .img files there are removed.
    internal static void ClearAlbums()
    {
        DeleteFolder(SmallFolder);
        if (!Directory.Exists(AlbumFolder)) return;
        foreach (var file in Directory.EnumerateFiles(AlbumFolder, "*.img"))
        {
            TryDelete(file);
        }
    }

    internal static void ClearVideoThumbnails()
    {
        DeleteFolder(VideoThumbnailFolder);
        DeleteFolder(SmallFolder);
    }

    // Enough for a few thousand covers.
    private const long MostKept = 64 * 1024 * 1024;

    // Nothing here is needed to start, so it waits until the app is quiet.
    internal static async Task TidyLaterAsync()
    {
        // Left by an earlier run with caching off. This run may be writing there before long.
        await Task.Run(() => DeleteFolder(TransientFolder)).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        foreach (var folder in new[] { AlbumFolder, ArtistFolder, SmallFolder, VideoThumbnailFolder })
        {
            CoreFiles.TrimPictures(folder, MostKept);
        }
    }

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
