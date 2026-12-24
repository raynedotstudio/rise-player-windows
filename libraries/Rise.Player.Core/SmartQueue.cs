namespace Rise.App.Player;

/// <summary>What Smart queue knows about a song: enough to judge how alike two songs are.</summary>
public sealed record SongTraits(string Path, string Title, string Artist, string Album = "", string Genre = "", uint Year = 0)
{
    /// <summary>The same song from any source: its title and artist, ignoring case, spacing and punctuation.</summary>
    public string SongKey => Normalize(Title) + "|" + Normalize(Artist);

    // Made for each row of the queue, so it is worked out here rather than by the core (its smart::song_key).
    private static string Normalize(string text) =>
        new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
