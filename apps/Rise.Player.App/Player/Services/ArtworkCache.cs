using System;
using System.Threading.Tasks;

namespace Rise.App.Player.Services;

/// <summary>When the folders of kept pictures are tidied (see <see cref="PictureFolders"/>).</summary>
internal static class ArtworkCache
{
    // Nothing here is needed to start, so it waits until the app is quiet.
    internal static async Task TidyLaterAsync()
    {
        // This run may be writing there before long.
        await Task.Run(PictureFolders.ForgetPassing).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
        PictureFolders.Trim();
    }
}
