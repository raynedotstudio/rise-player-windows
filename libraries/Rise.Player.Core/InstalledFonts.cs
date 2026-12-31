using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>The fonts on this computer, as <c>rise-player-core/rise-system/src/fonts.rs</c> finds them.</summary>
public static class InstalledFonts
{
    public static IEnumerable<string> Families => Ask("fonts.families", new(), Json.StringArray) ?? [];
}
