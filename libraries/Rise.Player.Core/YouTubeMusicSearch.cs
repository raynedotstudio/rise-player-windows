using System;

namespace Rise.App.Player;

/// <summary>
/// Builds the YouTube Music search page that yt-dlp reads. Its results are the music uploads, not general YouTube videos.
/// </summary>
public static class YouTubeMusicSearch
{
    public static string SearchUrl(string query) =>
        $"https://music.youtube.com/search?q={Uri.EscapeDataString(query)}";

    // Watch page on YouTube Music, so the link is treated as a music track rather than a video.
    public static string WatchUrl(string videoId) => $"https://music.youtube.com/watch?v={videoId}";

    // Watch page on YouTube itself, which plays as video; the YouTube Music page of the same upload plays audio only.
    public static string VideoWatchUrl(string videoId) => $"https://www.youtube.com/watch?v={videoId}";

    // Video IDs are 11 characters. Channel (UC...) and playlist (VL.../PL...) IDs are longer.
    public static bool IsVideoId(string? id) => id is { Length: 11 };
}
