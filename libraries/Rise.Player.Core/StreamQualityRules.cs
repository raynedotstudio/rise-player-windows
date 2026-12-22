namespace Rise.App.Player;

/// <summary>Turns the stream quality setting into a yt-dlp format selector.</summary>
public static class StreamQualityRules
{
    private static readonly int[] Heights = { 720, 1080, 1440, 2160, 4320 };

    // A screen this close above a step gains nothing visible from the next one, which costs about twice the memory.
    private const double UpscaleTolerance = 1.1;

    /// <summary>
    /// The selector for a quality preset. Auto picks the best stream the screen can show: a 4K video on a 1080p screen
    /// takes four times the memory and decoding work for the same picture.
    /// </summary>
    public static string FormatSelector(string quality, int screenWidth, int screenHeight) => quality switch
    {
        "1080" => UpTo(1080),
        "720" => UpTo(720),
        "audio" => "bestaudio/best",
        _ => ScreenHeightLimit(screenWidth, screenHeight) is { } height ? UpTo(height) : "",
    };

    /// <summary>The largest video height worth playing on a screen, or null when the screen is unknown or larger than any video.</summary>
    public static int? ScreenHeightLimit(int screenWidth, int screenHeight)
    {
        if (screenWidth <= 0 || screenHeight <= 0) return null;
        // A 16:9 video is limited by the width of a tall screen, and by the height of a wide one.
        var needed = Math.Min(screenHeight, screenWidth * 9d / 16) / UpscaleTolerance;
        foreach (var height in Heights)
            if (height >= needed) return height;
        return null;
    }

    // Falls back to any stream when a site offers none within the limit or does not say how large they are.
    private static string UpTo(int height) => $"bestvideo[height<=?{height}]+bestaudio/best[height<=?{height}]/best";
}
