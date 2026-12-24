using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>Turns the stream quality setting into a yt-dlp format selector.</summary>
public static class StreamQualityRules
{
    /// <summary>
    /// The selector for a quality preset. Auto picks the best stream the screen can show: a 4K video on a 1080p screen
    /// takes four times the memory and decoding work for the same picture.
    /// </summary>
    public static string FormatSelector(string quality, int screenWidth, int screenHeight) =>
        Ask("streaming.formatSelector", With("quality", quality).Add("screenWidth", screenWidth).Add("screenHeight", screenHeight), Json.String)!;
}
