using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>How the picture of a 360° or 180° video is laid out. A 3D one has a picture for each eye.</summary>
public enum SphereLayout
{
    /// <summary>All around, for both eyes.</summary>
    Full,
    FullTopBottom,
    FullSideBySide,
    /// <summary>Only what is in front, for both eyes.</summary>
    Half,
    HalfSideBySide,
    /// <summary>As a round lens sees it.</summary>
    FisheyeSideBySide,
    /// <summary>The six sides of a cube, as YouTube sends them.</summary>
    Cubemap,
}

/// <summary>Where the viewer of a 360° video looks and how wide they see, in degrees.</summary>
public sealed record SphericalView(double Yaw, double Pitch, double Fov, SphereLayout Layout)
{
    /// <summary>The layout a file says its video has. Null for an ordinary video.</summary>
    public static SphereLayout? LayoutOf(string path) => Ask("sphere.layoutOf", With("path", path), Json.NullableSphereLayout);

    /// <summary>Straight ahead.</summary>
    public static SphericalView Front(SphereLayout layout) =>
        Ask("sphere.front", With("layout", layout, Json.SphereLayout), Json.SphericalView)!;

    /// <summary>Turned by so many degrees.</summary>
    internal SphericalView Turned(double right, double up) =>
        Ask("sphere.turn", With("view", this, Json.SphericalView).Add("right", right, Json.Double).Add("up", up, Json.Double), Json.SphericalView)!;

    /// <summary>After the picture was dragged on a surface of this width. It follows the pointer.</summary>
    internal SphericalView Dragged(double across, double down, double width) =>
        Ask("sphere.drag",
            With("view", this, Json.SphericalView).Add("across", across, Json.Double).Add("down", down, Json.Double)
                .Add("width", width, Json.Double),
            Json.SphericalView)!;

    internal SphericalView Widened(double degrees) =>
        Ask("sphere.widen", With("view", this, Json.SphericalView).Add("degrees", degrees, Json.Double), Json.SphericalView)!;

    /// <summary>Where a view that glides to another is after some time. It is that one once it is close to it.</summary>
    internal SphericalView Glided(SphericalView target, double seconds) =>
        Ask("sphere.glide",
            With("view", this, Json.SphericalView).Add("target", target, Json.SphericalView).Add("seconds", seconds, Json.Double),
            Json.SphericalView)!;

    /// <summary>Has <paramref name="player"/> show its video as seen like this. Null shows the picture as it is.</summary>
    public static void Show(RisePlayer player, SphericalView? view, string shader) => player.LookAround(view, Json.SphericalView, shader);
}
