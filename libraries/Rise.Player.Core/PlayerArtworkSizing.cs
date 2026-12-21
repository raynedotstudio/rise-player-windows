namespace Rise.App.Player;

public readonly record struct PlayerArtworkSizes(double Artwork, double CompactArtwork, double InfoMaxWidth, double CompactCardMaxWidth);

// Sizes the artwork and track cards from the window, so the video and music layouts scale together.
public static class PlayerArtworkSizing
{
    public static PlayerArtworkSizes Calculate(double windowWidth, double windowHeight)
    {
        var artwork = Math.Clamp(Math.Min(windowWidth * 0.34, windowHeight * 0.45), 112, 360);
        var compact = Math.Clamp(Math.Min(windowWidth * 0.12, windowHeight * 0.16), 56, 128);
        return new PlayerArtworkSizes(
            artwork,
            compact,
            Math.Clamp(windowWidth - artwork - 104, 140, 560),
            Math.Max(100, Math.Min(620, windowWidth - 40)));
    }
}
