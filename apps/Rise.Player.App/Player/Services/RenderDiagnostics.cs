using Rise.App.Player.Services;

namespace Rise.App.Player;

// What the renderer does, in render.log.
internal static class RenderDiagnostics
{
    internal static void Write(string message) => AppLog.Append("render.log", message);
}
