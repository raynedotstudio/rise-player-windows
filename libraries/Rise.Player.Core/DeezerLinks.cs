using System;
using System.Linq;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>What a Deezer link opens. The names are the ones Deezer's addresses use, in lower case.</summary>
public enum DeezerItemKind { Track, Album, Artist }

/// <summary>Finds the Deezer page of a song, album or artist through Deezer's search, which needs no account.</summary>
public static class DeezerLinks
{
    public static string ApiUrl(DeezerItemKind kind, string title, string artist)
    {
        var name = kind.ToString().ToLowerInvariant();
        // Quotes hold a name together in the search, so a name cannot contain them.
        static string Quoted(string text) => $"\"{text.Replace('"', ' ').Trim()}\"";
        var query = kind == DeezerItemKind.Artist ? title.Trim()
            : string.IsNullOrWhiteSpace(artist) ? $"{name}:{Quoted(title)}"
            : $"artist:{Quoted(AlbumIdentity.Names(artist).FirstOrDefault() ?? artist)} {name}:{Quoted(title)}";
        return $"https://api.deezer.com/search/{name}?q={Uri.EscapeDataString(query)}&limit=10";
    }

    /// <summary>Deezer's own search page, for when the item itself is not found.</summary>
    public static string SearchPage(string query) => $"https://www.deezer.com/search/{Uri.EscapeDataString(query.Trim())}";

    /// <summary>The link of the first result that is the item asked for, or null when none is.</summary>
    public static string? Find(JsonElement results, DeezerItemKind kind, string title, string artist)
    {
        if (results.ValueKind != JsonValueKind.Object || !results.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Text(item, "link") is not { } link || !IsDeezerPage(link)) continue;
            var matches = kind == DeezerItemKind.Artist
                ? string.Equals(Text(item, "name")?.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase)
                : AlbumIdentity.IsAlbum(Text(item, "title") ?? "", item.TryGetProperty("artist", out var by) ? Text(by, "name") ?? "" : "", title, artist);
            if (matches) return link;
        }
        return null;
    }

    private static bool IsDeezerPage(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && (uri.Host is "www.deezer.com" or "deezer.com");

    private static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
