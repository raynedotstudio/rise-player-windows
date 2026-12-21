using Rise.Library.Native;

namespace Rise.App.Player;

public readonly record struct PlayerArtworkSizes(double Artwork, double CompactArtwork, double InfoMaxWidth, double CompactCardMaxWidth);

public static class PlayerArtworkSizing
{
    public static PlayerArtworkSizes Calculate(double windowWidth, double windowHeight)
    {
        var s = RiseCoreNative.CalculatePlayerArtworkSizes(windowWidth, windowHeight);
        return new PlayerArtworkSizes(s.Artwork, s.CompactArtwork, s.InfoMaxWidth, s.CompactCardMaxWidth);
    }
}
