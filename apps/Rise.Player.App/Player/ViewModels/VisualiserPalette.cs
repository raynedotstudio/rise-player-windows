using Rise.App.Player.Extensions;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Pushes the palette for the current track to the loaded visualiser. The album-art source reads the art asynchronously.
internal static class VisualiserPalette
{
    internal static void Apply(byte[]? albumArt)
    {
        if (!FrameRendererFacade.IsAvailable) return;
        var source = PlayerSettingsStore.Instance.VisualiserColourSource;
        if (source != "AlbumArt")
        {
            FrameRendererFacade.SetPaletteFromSource(source, PlayerSettingsStore.Instance.CustomVisualiserColours);
            return;
        }
        _ = FrameRendererFacade.SetPaletteFromAlbumArtAsync(albumArt);
    }
}
