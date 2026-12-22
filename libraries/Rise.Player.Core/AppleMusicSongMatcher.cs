using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rise.App.Player;

/// <summary>
/// Finds the catalog song that is the same recording as a song in the listener's library. Apple gives no catalog id for
/// some library songs (matched, bought, or since reissued under a new id), and its web player starts only catalog songs
/// reliably.
/// </summary>
public static partial class AppleMusicSongMatcher
{
    // Reissues trim or pad the ends by a second or two. A live or extended version differs by much more.
    private static readonly TimeSpan DurationTolerance = TimeSpan.FromSeconds(4);

    /// <summary>
    /// The song that a library song's own response (read with <c>include=catalog</c>) describes; its
    /// <see cref="MusicTrack.AppleMusicId"/> is the catalog id when Apple names one. Null when it holds no song.
    /// </summary>
    public static MusicTrack? ParseLibrarySong(string json)
    {
        if (AppleMusicApiParser.ParseTracks(json).Tracks is not [var song, ..]) return null;
        if (AppleMusicLink.IsNumeric(song.AppleMusicId ?? "")) return song;
        using var document = JsonDocument.Parse(json);
        var catalogId = document.RootElement.ReadArray("data").FirstOrDefault()
            .ReadObject("relationships")?.ReadObject("catalog")?.ReadArray("data")
            .Select(resource => resource.ReadString("id"))
            .FirstOrDefault(AppleMusicLink.IsNumeric);
        return catalogId is null ? song : song with { AppleMusicId = catalogId };
    }

    /// <summary>The songs in a catalog search's response, best match first as Apple ranks them.</summary>
    public static IReadOnlyList<MusicTrack> ParseSongSearch(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ReadObject("results")?.ReadObject("songs") is { } songs
                ? AppleMusicApiParser.ParseTracks(songs.GetRawText()).Tracks
                : Array.Empty<MusicTrack>();
        }
        catch (JsonException)
        {
            return Array.Empty<MusicTrack>();
        }
    }

    /// <summary>
    /// The catalog id of the candidate that is the same recording as <paramref name="wanted"/>: the same title, a
    /// shared artist and the same length, from the same album when there is a choice. Null when none is, since playing
    /// a different song is worse than looking elsewhere.
    /// </summary>
    public static string? FindSame(MusicTrack wanted, IEnumerable<MusicTrack> candidates)
    {
        string? other = null;
        foreach (var candidate in candidates)
        {
            if (candidate.AppleMusicId is not { } id || !AppleMusicLink.IsNumeric(id)) continue;
            if (!string.Equals(TitleKey(candidate.Title), TitleKey(wanted.Title), StringComparison.OrdinalIgnoreCase)) continue;
            if (!AlbumIdentity.ShareAnArtist(candidate.Artist, wanted.Artist)) continue;
            if (wanted.Duration > TimeSpan.Zero && candidate.Duration > TimeSpan.Zero &&
                (wanted.Duration - candidate.Duration).Duration() > DurationTolerance) continue;
            if (AlbumEditions.AreSameAlbum(candidate.Album, wanted.Album)) return id;
            other ??= id;
        }
        return other;
    }

    /// <summary>What to search the catalog for: the title without its guests, and the artist.</summary>
    public static string SearchTerm(MusicTrack wanted) => $"{GuestCredit().Replace(wanted.Title, "")} {wanted.Artist}".Trim();

    // Guests are written into some titles and left out of others for the same recording. Words such as "Live" and
    // "Remix" stay, because they name a different one.
    private static string TitleKey(string title)
    {
        var plain = GuestCredit().Replace(title, "").Replace('’', '\'').Trim();
        var letters = string.Concat(plain.Where(char.IsLetterOrDigit));
        return letters.Length > 0 ? letters : plain;
    }

    [GeneratedRegex(@"\s*[\(\[](feat\.?|ft\.?|featuring|with)\s[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex GuestCredit();
}
