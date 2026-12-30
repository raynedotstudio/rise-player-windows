namespace Rise.App.Player;

public readonly record struct ArgbColor(byte Alpha, byte Red, byte Green, byte Blue);

public readonly record struct OmbrePalette(ArgbColor TopStart, ArgbColor TopEnd, ArgbColor BottomStart, ArgbColor BottomEnd);

// Colour choices for the player's overlays, separated from the XAML that applies them.
public static class PlayerThemePalette
{
    private static readonly ArgbColor Transparent = new(0x00, 0x00, 0x00, 0x00);
    private static readonly ArgbColor TransparentWhite = new(0x00, 0xFF, 0xFF, 0xFF);

    public static OmbrePalette Ombre(bool lightTheme) => lightTheme
        ? new OmbrePalette(
            new ArgbColor(0xCC, 0xFF, 0xFF, 0xFF),
            TransparentWhite,
            TransparentWhite,
            new ArgbColor(0xE6, 0xFF, 0xFF, 0xFF))
        : new OmbrePalette(
            new ArgbColor(0x99, 0x00, 0x00, 0x00),
            Transparent,
            Transparent,
            new ArgbColor(0xB8, 0x00, 0x00, 0x00));
}
