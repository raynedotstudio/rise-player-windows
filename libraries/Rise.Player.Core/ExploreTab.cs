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
    /// <summary>Upcoming concerts in the big cities of the listener's country.</summary>
    Concerts,
    /// <summary>Spotify's Home, whole or narrowed to one of its chips.</summary>
    Home,
    /// <summary>The Homes of both services, as one page.</summary>
    Together
}

/// <summary>What Spotify lets the listener narrow its Home to, such as podcasts.</summary>
/// <param name="Id">What to ask for.</param>
/// <param name="Name">In the listener's language; empty for a page the app has its own word for.</param>
public sealed record StreamingChip(string Id, string Name);

public static class ExploreTabs
{
    /// <summary>
    /// The tabs for the services shown; none without one. What the listener has saved is among their own music, so there
    /// is no tab for it.
    /// </summary>
    public static IReadOnlyList<ExploreTab> For(params StreamingProvider[] shown) =>
        Ask("streaming.exploreTabs", With("shown", shown, Json.StreamingProviderArray), Json.ExploreTabArray)!;
}
