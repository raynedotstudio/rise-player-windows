using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rise.App.Player;

/// <summary>What Smart queue knows about a song: enough to judge how alike two songs are.</summary>
public sealed record SongTraits(string Path, string Title, string Artist, string Album = "", string Genre = "", uint Year = 0)
{
    /// <summary>The same song from any source: its title and artist, ignoring case, spacing and punctuation.</summary>
    public string SongKey => SmartQueuePicker.Normalize(Title) + "|" + SmartQueuePicker.Normalize(Artist);
}

/// <summary>
/// Picks songs from the user's own library that suit the song playing, for Smart queue when no streaming service
/// can recommend any: the same artists, genres and era score highest, and no artist takes over the picks. No I/O.
/// </summary>
public static partial class SmartQueuePicker
{
    private const int SameArtistScore = 4;
    private const int SharedGenreScore = 3;
    private const int SameEraScore = 1;
    private const uint EraYears = 5;
    private const int MostPerArtist = 2;

    /// <summary>
    /// Up to <paramref name="count"/> songs like <paramref name="seed"/>, best first with some variety. Songs whose
    /// path or <see cref="SongTraits.SongKey"/> is in <paramref name="exclude"/> are never picked. When nothing in
    /// the library is alike, songs are picked at random so the music keeps playing.
    /// </summary>
    public static IReadOnlyList<SongTraits> Pick(SongTraits seed, IEnumerable<SongTraits> library, ISet<string> exclude, int count, Random random)
    {
        if (count <= 0) return Array.Empty<SongTraits>();
        var seedGenres = Genres(seed.Genre);
        var seedArtist = Normalize(seed.Artist);
        var candidates = library
            .Where(song => !exclude.Contains(song.Path) && !exclude.Contains(song.SongKey) && song.SongKey != seed.SongKey)
            .DistinctBy(song => song.SongKey)
            // A little randomness breaks ties, so the same library does not always give the same picks.
            .Select(song => (Song: song, Score: Score(song, seedArtist, seedGenres, seed.Year) + random.NextDouble()))
            .OrderByDescending(pick => pick.Score)
            .ToList();
        if (candidates.Count == 0) return Array.Empty<SongTraits>();

        var picks = new List<SongTraits>(count);
        var perArtist = new Dictionary<string, int>(StringComparer.Ordinal);
        // Alike songs first, keeping any one artist to a few; then, if still short, whatever is left.
        foreach (var (song, score) in candidates)
        {
            if (picks.Count == count) break;
            if (score < 1) break;
            var artist = Normalize(song.Artist);
            if (perArtist.GetValueOrDefault(artist) >= MostPerArtist) continue;
            perArtist[artist] = perArtist.GetValueOrDefault(artist) + 1;
            picks.Add(song);
        }
        foreach (var (song, _) in candidates)
        {
            if (picks.Count == count) break;
            if (!picks.Contains(song)) picks.Add(song);
        }
        return picks;
    }

    private static int Score(SongTraits song, string seedArtist, HashSet<string> seedGenres, uint seedYear)
    {
        var score = 0;
        if (seedArtist.Length > 0 && Normalize(song.Artist) == seedArtist) score += SameArtistScore;
        if (seedGenres.Count > 0 && Genres(song.Genre).Overlaps(seedGenres)) score += SharedGenreScore;
        if (seedYear > 0 && song.Year > 0 && Math.Abs((long)song.Year - seedYear) <= EraYears) score += SameEraScore;
        return score;
    }

    // Tags can hold several genres ("Rock; Indie").
    private static HashSet<string> Genres(string genre) =>
        GenreSeparator().Split(genre).Select(Normalize).Where(g => g.Length > 0).ToHashSet(StringComparer.Ordinal);

    internal static string Normalize(string text) =>
        new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    [GeneratedRegex(@"[;,/|]")]
    private static partial Regex GenreSeparator();
}

/// <summary>Reads Spotify's track recommendations (its autoplay radio for a track). No I/O.</summary>
public static partial class SpotifyRecommendationParser
{
    /// <summary>
    /// The Spotify track ids a radio response recommends, in its order, without the seed or repeats. The response's
    /// layout varies between Spotify's versions, so every track URI in it is read.
    /// </summary>
    public static IReadOnlyList<string> TrackIds(string json, string? seedId)
    {
        var ids = new List<string>();
        foreach (Match match in TrackUri().Matches(json))
        {
            var id = match.Groups[1].Value;
            if (id != seedId && !ids.Contains(id)) ids.Add(id);
        }
        return ids;
    }

    /// <summary>The Spotify id of the track with this title by this artist in a <c>searchDesktop</c> response; null when none.</summary>
    public static string? FindTrackId(string json, string title, string artist)
    {
        var wantedTitle = SmartQueuePicker.Normalize(title);
        var wantedArtist = SmartQueuePicker.Normalize(artist);
        if (wantedTitle.Length == 0) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var items = document.RootElement.ReadObject("data")?.ReadObject("searchV2")?.ReadObject("tracksV2")?.ReadArray("items");
            if (items is null) return null;
            foreach (var item in items)
            {
                var track = item.ReadObject("item")?.ReadObject("data") ?? item.ReadObject("data") ?? item;
                if (SmartQueuePicker.Normalize(track.ReadString("name")) != wantedTitle) continue;
                var artists = track.ReadObject("artists")?.ReadArray("items")
                    .Select(a => SmartQueuePicker.Normalize(a.ReadObject("profile")?.ReadString("name") ?? "")) ?? [];
                if (wantedArtist.Length > 0 && !artists.Any(name => name.Length > 0 && (wantedArtist.Contains(name) || name.Contains(wantedArtist))))
                    continue;
                if (SpotifyTrackUri.IdFromUri(track.ReadString("uri")) is { } id) return id;
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"spotify:track:([A-Za-z0-9]{22})")]
    private static partial Regex TrackUri();
}
