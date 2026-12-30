using System;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>Stills of videos, which the shared core finds once for each and keeps on disk.</summary>
internal static class VideoThumbnailArtwork
{
    internal static void ClearMemory() => StreamingShell.Client.ForgetStills();

    public static Task<Uri?> LoadAsync(LibraryHubEntry video, bool cacheToDisk) =>
        LoadAsync(video.Paths.Count > 0 ? video.Paths[0] : null, cacheToDisk);

    public static async Task<Uri?> LoadAsync(string? path, bool cacheToDisk)
    {
        if (path is null) return null;
        try
        {
            var folder = PictureFolders.Here.For(PictureFolders.Here.Videos, cacheToDisk);
            return await StreamingShell.Client.VideoStillAsync(path, folder) is { } still ? new Uri(still) : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }
}
