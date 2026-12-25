using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>A tab of the Explore page. Each streaming service offers its own set.</summary>
public enum ExploreTab
{
    /// <summary>Apple Music's Home: picks made for the listener.</summary>
    ListenNow,
    /// <summary>Apple Music's New: this week's releases and playlists, the same for everyone.</summary>
    New,
    Radio,
    Charts,
    /// <summary>Spotify's Home.</summary>
    Home,
    LikedSongs
}

public static class ExploreTabs
{
    /// <summary>
    /// The tabs for the service signed in to; none without one. What the listener has saved is among their own music, so
    /// there is no tab for it.
    /// </summary>
    public static IReadOnlyList<ExploreTab> For(StreamingProvider? signedIn) =>
        Ask("streaming.exploreTabs",
            With("signedIn", signedIn, Json.NullableStreamingProvider), Json.ExploreTabArray)!;
}
