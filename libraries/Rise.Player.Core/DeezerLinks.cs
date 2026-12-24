using System.Text.Json;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>What a Deezer link opens. The names are the ones Deezer's addresses use, in lower case.</summary>
public enum DeezerItemKind { Track, Album, Artist }

/// <summary>Finds the Deezer page of a song, album or artist through Deezer's search, which needs no account.</summary>
public static class DeezerLinks
{
    /// <summary>Deezer's own search page, for when the item itself is not found.</summary>
    public static string SearchPage(string query) => Ask("deezer.searchPage", With("query", query), Json.String)!;

    /// <summary>The link of the first result that is the item asked for, or null when none is.</summary>
    public static string? Find(JsonElement results, DeezerItemKind kind, string title, string artist) =>
        results.ValueKind != JsonValueKind.Object ? null
            : Read("deezer.find", results.GetRawText(), Json.String, Item(kind, title, artist));

    private static Library.Native.RiseArguments Item(DeezerItemKind kind, string title, string artist) =>
        With("title", title).Add("artist", artist).Add("kind", kind, Json.DeezerItemKind);
}
