using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What an item has, or an action needs. The core has the same bits.</summary>
[Flags]
public enum PlaybackRequirement
{
    None = 0, Audio = 1, Video = 2, Subtitles = 4, MultipleAudio = 8,
    MultipleVideo = 16, MultipleSubtitles = 32, Chapters = 64, Seekable = 128
}

/// <summary>Something that can be done with a film or song beyond playing it.</summary>
/// <param name="Command">What mpv is told.</param>
/// <param name="Aspect">The shape it gives the picture, for those that do.</param>
public sealed record PlaybackAction(string Group, string Label, string Command, int Requires, string? Aspect = null)
{
    /// <summary>Every action, in the order menus have them.</summary>
    public static PlaybackAction[] All() => Ask("playback.actions", new(), Json.PlaybackActionArray)!;

    /// <summary>Whether an action can run with what the item has.</summary>
    public static bool CanRun(PlaybackRequirement requires, PlaybackRequirement has, bool isVisualising) =>
        Ask("playback.canRunAction", new RiseArguments().Add("requires", (long)requires).Add("features", (long)has).Add("isVisualising", isVisualising), Json.Boolean);

    /// <summary>What mpv is told to give the picture a shape, such as <c>16:9</c>.</summary>
    public static string AspectCommand(string shape) => Ask("playback.aspectCommand", With("shape", shape), Json.String)!;

    /// <summary>The size to draw a video at inside something else, as its width and height.</summary>
    public static int[] DrawingSize(int width, int height) =>
        Ask("playback.drawingSize", new RiseArguments().Add("width", Math.Max(0, width)).Add("height", Math.Max(0, height)), Json.Int32Array)!;
}
