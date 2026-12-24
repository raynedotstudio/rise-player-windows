using static Rise.App.Player.CoreCall;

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
        var song = path is null ? null : Ask("itunes.songOf", With("path", path), Json.StringArray);
        songId = song?[0] ?? string.Empty;
        storefront = song?[1];
        return song is not null;
    }
}
