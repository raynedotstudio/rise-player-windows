using Rise.Library.Native;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>Has the shared core hand memory that nothing is using back to the system.</summary>
public static class AppMemory
{
    /// <summary>Starts it, the first time.</summary>
    /// <param name="isPlayingVideo">While a video plays, no input does not mean that nothing is going on.</param>
    public static void LookAfter(bool isPlayingVideo) => Ask("memory.lookAfter", new RiseArguments().Add("isPlayingVideo", isPlayingVideo, Json.Boolean), Json.String);
}
