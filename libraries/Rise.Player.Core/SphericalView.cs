using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

// The 360° camera: look direction (yaw and pitch) and field of view, all in degrees.
public sealed record SphericalView(double Yaw, double Pitch, double Fov)
{
    internal static SphericalView Default { get; } = new(0, 0, 90);

    // After the picture was dragged across and down a surface of the given size. It follows the pointer.
    internal SphericalView Dragged(double across, double down, double width, double height) =>
        Ask("sphere.drag",
            With("view", this, Json.SphericalView).Add("across", across, Json.Double).Add("down", down, Json.Double)
                .Add("width", width, Json.Double).Add("height", height, Json.Double),
            Json.SphericalView)!;

    internal SphericalView Widened(double degrees) =>
        Ask("sphere.widen", With("view", this, Json.SphericalView).Add("degrees", degrees, Json.Double), Json.SphericalView)!;

    // Options for the bundled mpv360 shader.
    internal string ToMpvShaderOptions() => Ask("sphere.shaderOptions", With("view", this, Json.SphericalView), Json.String)!;
}
