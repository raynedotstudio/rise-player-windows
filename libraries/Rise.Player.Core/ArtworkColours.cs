namespace Rise.App.Player;

/// <summary>How much of a picture's colour its tints have.</summary>
public enum TintTone
{
    Soft,
    Normal,
    Vivid
}

/// <summary>
/// The colours the app takes from artwork, decided by the shared core (<c>rise-player-core/rise-core/src/colour.rs</c>). Colours
/// are <c>0xRRGGBB</c>.
/// </summary>
public static class ArtworkColours
{
    /// <summary>
    /// The liveliest colour there is a fair amount of in the cover of the song that plays; null for one without colour. It is
    /// only worked out once for each cover.
    /// </summary>
    public static int? OfPlaying(byte[] cover) => Rise.Library.Native.RiseCall.Invoke("colour.ofPlaying", null, cover, CoreCall.Json.NullableInt32);

    /// <summary>A pale tint with black text for the light theme; a deep shade with white text for the dark one.</summary>
    public static PageColours ForPage(int colour, bool lightTheme, TintTone tone = TintTone.Normal) =>
        CoreCall.Ask("colour.pageColours", Of(colour).Add("lightTheme", lightTheme).Add("tone", tone, CoreCall.Json.TintTone), CoreCall.Json.PageColours)!;

    public static bool IsLight(int colour) => CoreCall.Ask("colour.isLight", Of(colour), CoreCall.Json.Boolean);

    /// <summary>The tint behind a bar that shows what is playing; plain grey without a colour to go by.</summary>
    public static int BarTint(int? colour, bool lightTheme, TintTone tone = TintTone.Normal) => CoreCall.Ask("colour.barTint",
        CoreCall.With("colour", colour, CoreCall.Json.NullableInt32).Add("lightTheme", lightTheme).Add("tone", tone, CoreCall.Json.TintTone), CoreCall.Json.NullableInt32)!.Value;

    /// <summary>The shades of an accent colour: deeper ones for the light theme, brighter ones for the dark.</summary>
    public static AccentShades ShadesOf(int colour) => CoreCall.Ask("colour.accentShades", Of(colour), CoreCall.Json.AccentShades)!;

    /// <summary>The colour the user chose for the whole computer. Null when there is none.</summary>
    public static SystemAccent? SystemAccent => CoreCall.Ask("colour.systemAccent", new(), CoreCall.Json.SystemAccent);

    private static Rise.Library.Native.RiseArguments Of(int colour) => new Rise.Library.Native.RiseArguments().Add("colour", colour);
}

public sealed record PageColours(int Background, int Text);

public sealed record SystemAccent(int Base, AccentShades Shades);

public sealed record AccentShades(int Light1, int Light2, int Light3, int Dark1, int Dark2, int Dark3);
