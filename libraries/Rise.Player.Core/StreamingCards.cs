using System;
using Rise.Library;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>The library's menu that suits a service's item, and the most it may offer, in the core's bits.</summary>
public sealed record StreamingMenu(LibraryHubKind Kind, int Actions);

/// <summary>What the cards of a service's items do.</summary>
public static class StreamingCards
{
    /// <param name="isRow">Whether it is in a list of songs, and not a card.</param>
    public static StreamingMenu MenuOf(StreamingHomeItem item, bool isRow = false) =>
        Ask("streaming.menu", new Rise.Library.Native.RiseArguments().Add("isRow", isRow).Add("kind", item.Kind, Json.StreamingItemKind).Add("provider", item.Provider, Json.StreamingProvider), Json.StreamingMenu)!;

    /// <summary>
    /// How an item plays: as a song or video queued by itself, or by opening an address. Neither when it does not.
    /// </summary>
    public static (bool IsTrack, string? Address) PlaysAs(StreamingHomeItem item)
    {
        var plays = Ask("streaming.plays", With("item", item, Json.StreamingHomeItem), Json.JsonElement);
        return plays.ValueKind == System.Text.Json.JsonValueKind.Object
            ? (false, plays.GetProperty("address").GetString())
            : (plays.ValueEquals("track"), null);
    }

    /// <summary>
    /// The services the Explore page shows, of those signed in to: the one chosen, or all of them for null. One that is
    /// not signed in to leaves the first of the others.
    /// </summary>
    public static StreamingProvider[] ServicesToShow(StreamingProvider? chosen, StreamingProvider[] signedIn) =>
        Ask("streaming.servicesToShow", With("chosen", chosen, Json.NullableStreamingProvider).Add("signedIn", signedIn, Json.StreamingProviderArray), Json.StreamingProviderArray)!;

    /// <summary>Whether a page that was read this long ago can still be shown. Null is one that was not read.</summary>
    public static bool IsFresh(TimeSpan? age) =>
        Ask("streaming.isFresh", With("ageMs", (long?)age?.TotalMilliseconds, Json.NullableInt64), Json.Boolean);
}

/// <summary>The Concerts tab.</summary>
/// <param name="Nearby">Those near the listener.</param>
/// <param name="Feed">The country's big cities, when none are known nearby.</param>
/// <param name="LacksCity">There is no shelf for the city the listener chose.</param>
public sealed record ConcertsPage(ConcertShelf[] Nearby, StreamingHomeFeed? Feed, bool LacksCity);
