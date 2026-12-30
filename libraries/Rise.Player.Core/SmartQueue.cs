namespace Rise.App.Player;

/// <summary>A song by its name, to tell copies of it from different sources.</summary>
public sealed record SongTraits(string Path, string Title, string Artist)
{
    /// <summary>The same song from any source: its title and artist, ignoring case, spacing and punctuation.</summary>
    public string SongKey => Normalize(Title) + "|" + Normalize(Artist);

    // Made for each row of the queue, so it is worked out here rather than by the core (its smart::song_key).
    private static string Normalize(string text) =>
        new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
