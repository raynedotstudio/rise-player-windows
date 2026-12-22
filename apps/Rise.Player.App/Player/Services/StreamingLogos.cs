namespace Rise.App.Player.Services;

/// <summary>
/// Locations of the logos the app shows for each music streaming service.
/// </summary>
internal static class StreamingLogos
{
    public const string AppleMusic = "ms-appx:///Assets/Streaming/applemusic.png";
    public const string Spotify = "ms-appx:///Assets/Streaming/spotify.png";
    public const string YouTubeMusic = "ms-appx:///Assets/Streaming/ytmusic.png";
    public const string Deezer = "ms-appx:///Assets/Streaming/deezer.png";

    public static string For(StreamingProvider provider) => provider switch
    {
        StreamingProvider.Spotify => Spotify,
        _ => AppleMusic,
    };
}
