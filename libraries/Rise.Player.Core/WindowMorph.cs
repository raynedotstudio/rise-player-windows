using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>An area within a window's content, in pixels.</summary>
public readonly record struct PixelArea(double X, double Y, double Width, double Height);

/// <summary>
/// Turns a window into one of another size with other content, in one movement. The shared core shows pictures of the
/// window before and after, and hides the window itself meanwhile. The hero is what both have in common, such as the cover.
/// </summary>
public static class WindowMorph
{
    /// <summary>Puts a picture in the window's place, so it can change unseen. False if it has to do without.</summary>
    public static bool Begin(nint window, PixelArea hero) =>
        Ask("windowMorph.begin", new RiseArguments().Add("window", (long)window, Json.Int64).Add("hero", hero, Json.PixelArea), Json.Boolean);

    /// <summary>The window has its new place and size, but perhaps not its new content yet.</summary>
    public static void Go(PixelArea hero) => Ask("windowMorph.go", new RiseArguments().Add("hero", hero, Json.PixelArea), Json.String);

    /// <summary>The window shows its new content.</summary>
    public static void Arrive(PixelArea hero) => Ask("windowMorph.arrive", new RiseArguments().Add("hero", hero, Json.PixelArea), Json.String);

    /// <summary>Shows the window itself again at once.</summary>
    public static void Finish() => Ask("windowMorph.finish", new RiseArguments(), Json.String);
}
