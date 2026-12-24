using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>
/// The equaliser as the player needs to know it. It is shared with the separate equaliser app through a file, whose
/// form and presets are in the shared core.
/// </summary>
/// <param name="Profile">The preset's name, or whatever the equaliser app calls its own.</param>
/// <param name="Filter">The engine's <c>af</c>; empty when there is nothing to change.</param>
/// <param name="Revision">Differs after every change; 0 when nothing was ever chosen.</param>
public sealed record Equaliser(string Profile, string Filter, long Revision)
{
    /// <summary>What the file says. Without a file, the equaliser is flat.</summary>
    public static Equaliser Read(string path) => Ask("equaliser.read", With("path", path), Json.Equaliser)!;

    /// <summary>Chooses a preset, and tells the equaliser app.</summary>
    public static Equaliser Choose(string path, string profile) => Ask("equaliser.choose", With("path", path).Add("profile", profile), Json.Equaliser)!;
}
