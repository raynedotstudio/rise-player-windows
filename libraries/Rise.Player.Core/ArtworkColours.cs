namespace Rise.App.Player;

/// <summary>How much of a picture's colour its tints have.</summary>
public enum TintTone
{
    Soft,
    Normal,
    Vivid
}

/// <summary>
/// The colours the app takes from artwork, decided by the shared core (<c>native/rise-core/src/colour.rs</c>). Colours
/// are <c>0xRRGGBB</c>, and pictures packed BGRA.
/// </summary>
public static class ArtworkColours
{
    /// <summary>A deep shade of what a picture is like overall; null for one without colour.</summary>
    public static int? PageBackground(byte[] pixels, int width) => FromPicture("colour.pageBackground", pixels, width);

    /// <summary>The liveliest colour there is a fair amount of; null for a picture without colour.</summary>
    public static int? Accent(byte[] pixels, int width) => FromPicture("colour.accent", pixels, width);

    /// <summary>A pale tint with black text for the light theme; a deep shade with white text for the dark one.</summary>
    public static PageColours ForPage(int colour, bool lightTheme, TintTone tone = TintTone.Normal) =>
        CoreCall.Ask("colour.pageColours", Of(colour).Add("lightTheme", lightTheme).Add("tone", tone, CoreCall.Json.TintTone), CoreCall.Json.PageColours)!;

    public static bool IsLight(int colour) => CoreCall.Ask("colour.isLight", Of(colour), CoreCall.Json.Boolean);

    /// <summary>The tint behind a bar that shows what is playing; plain grey without a colour to go by.</summary>
    public static int BarTint(int? colour, bool lightTheme, TintTone tone = TintTone.Normal) => CoreCall.Ask("colour.barTint",
        CoreCall.With("colour", colour, CoreCall.Json.NullableInt32).Add("lightTheme", lightTheme).Add("tone", tone, CoreCall.Json.TintTone), CoreCall.Json.NullableInt32)!.Value;

    /// <summary>The shades of an accent colour: deeper ones for the light theme, brighter ones for the dark.</summary>
    public static AccentShades ShadesOf(int colour) => CoreCall.Ask("colour.accentShades", Of(colour), CoreCall.Json.AccentShades)!;

    private static Rise.Library.Native.RiseArguments Of(int colour) => new Rise.Library.Native.RiseArguments().Add("colour", colour);

    private static int? FromPicture(string method, byte[] pixels, int width) => Rise.Library.Native.RiseCall.Invoke(
        method, new Rise.Library.Native.RiseArguments().Add("width", width), pixels, CoreCall.Json.NullableInt32);
}

public sealed record PageColours(int Background, int Text);

public sealed record AccentShades(int Light1, int Light2, int Light3, int Dark1, int Dark2, int Dark3);
