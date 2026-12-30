using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Pushes the palette for the current track to the loaded visualiser. The album-art source reads the art asynchronously.
internal static class VisualiserPalette
{
    private static int latest;

    internal static void Apply(byte[]? albumArt)
    {
        if (!FrameRendererFacade.IsAvailable) return;
        var request = Interlocked.Increment(ref latest);
        var source = PlayerSettingsStore.Instance.VisualiserColourSource;
        if (source != "AlbumArt")
        {
            FrameRendererFacade.SetPaletteFromSource(source, PlayerSettingsStore.Instance.CustomVisualiserColours);
            return;
        }
        _ = Task.Run(async () =>
        {
            // Requests to extensions are JSON, so the cover is sent as text. A whole one makes megabytes of it for each song,
            // which .NET is slow to give back.
            var small = albumArt is { Length: > 0 } cover ? CoreFiles.CoverSample(cover) : null;
            // A skipped song's cover can be ready after the next one's.
            if (request == Volatile.Read(ref latest)) await FrameRendererFacade.SetPaletteFromAlbumArtAsync(small);
        });
    }
}
