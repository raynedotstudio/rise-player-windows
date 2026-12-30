using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Rise.App.Player.Services;

/// <summary>
/// Shows covers from small copies. Windows keeps the whole file of every picture that is shown in memory, and the
/// files of artists and playlists are often a hundred times larger than what is seen of them.
/// </summary>
internal static class SmallCovers
{
    // Pictures shown larger than this are few, and are shown as they are.
    private const int LargestWidth = 300;

    /// <summary>Fills <paramref name="picture"/> with a cover that is shown <paramref name="width"/> wide.</summary>
    internal static async void Show(BitmapImage picture, Uri cover, int width)
    {
        var fitting = LibraryHubController.InSize(cover, width);
        if (width <= LargestWidth && (cover.IsFile || cover.Scheme is "https" or "http"))
        {
            try
            {
                var address = fitting.IsFile ? fitting.LocalPath : fitting.AbsoluteUri;
                var pixels = LibraryHubController.PixelsAcross(width);
                var folder = PictureFolders.Here.For(PictureFolders.Here.Small, PlayerSettingsStore.Instance.CacheAlbumArt);
                // A picture in a file is read and made smaller on the thread that asks.
                if (await Task.Run(() => StreamingShell.Client.SmallCoverAsync(address, pixels, folder)) is { } small)
                    fitting = new Uri(small);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
        picture.UriSource = fitting;
    }
}
