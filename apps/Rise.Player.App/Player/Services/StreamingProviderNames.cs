namespace Rise.App.Player.Services;

/// <summary>The names the app shows for each music streaming service.</summary>
internal static class StreamingProviderNames
{
    public static string Of(StreamingProvider provider) => provider switch
    {
        StreamingProvider.Spotify => "Spotify",
        _ => "Apple Music",
    };
}
