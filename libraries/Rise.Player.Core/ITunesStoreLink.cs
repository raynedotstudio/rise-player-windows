using System.Globalization;
using System.Text.Json;

namespace Rise.App.Player;

/// <summary>Finds a song's page in the iTunes Store, which sells most of what Apple Music streams. No I/O.</summary>
public static class ITunesStoreLink
{
    /// <summary>
    /// The Apple Music song a queue path or link plays: its catalog or library id, and the storefront when the link
    /// names one. False for anything else.
    /// </summary>
    public static bool TryGetSong(string? path, out string songId, out string? storefront)
    {
        storefront = null;
        if (AppleMusicTrackUri.TryGetSongId(path, out var id))
        {
            songId = id;
            return true;
        }
        if (AppleMusicLink.TryParse(path, out var link) && link.Kind == AppleMusicLinkKind.Song)
        {
            songId = link.Id;
            // A library link names no storefront, so its default says nothing about the listener's.
            if (!link.IsLibrary) storefront = link.Storefront;
            return true;
        }
        songId = string.Empty;
        return false;
    }

    /// <summary>
    /// The song's page from the iTunes lookup of its id, or null when the store does not have it. The store has no
    /// pages for songs alone: a song is shown on its album's. An itmss link opens in the iTunes app itself.
    /// </summary>
    public static string? FromLookup(string json, string songId, string storefront)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var result in document.RootElement.ReadArray("results"))
        {
            if (ReadId(result, "trackId") == songId && ReadId(result, "collectionId") is { } album)
                return $"itmss://itunes.apple.com/{storefront}/album/id{album}?i={songId}&app=itunes";
        }
        return null;
    }

    // The lookup gives its ids as numbers.
    private static string? ReadId(JsonElement result, string name) =>
        result.TryGetProperty(name, out var id) && id.TryGetInt64(out var value) ? value.ToString(CultureInfo.InvariantCulture) : null;
}
