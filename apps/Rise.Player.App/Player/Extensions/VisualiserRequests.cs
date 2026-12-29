namespace Rise.App.Player.Extensions;

// The request names an extension uses for visualisations. The visualiser extension handles these;
// the player calls them only when some loaded extension has registered them.
internal static class VisualiserRequests
{
    internal const string SetTransparentBackground = "visualiser.setTransparentBackground";
    internal const string SetUseAlbumArtColours = "visualiser.setUseAlbumArtColours";
    internal const string SetPaletteFromSource = "visualiser.setPaletteFromSource";
    internal const string SetPaletteFromAlbumArt = "visualiser.setPaletteFromAlbumArt";
    internal const string SelectPreset = "visualiser.selectPreset";
    internal const string Menu = "visualiser.menu";
    internal const string AddPreset = "visualiser.addPreset";
}
