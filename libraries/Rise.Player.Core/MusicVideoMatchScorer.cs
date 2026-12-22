using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Rise.App.Player;

/// <summary>
/// Picks the official upload of a music video among YouTube search hits. It is stricter than a song match about what
/// it accepts (a lyric video, a live take or a cover is the wrong video) and looser about length, since an upload
/// often runs a little longer than the service's own cut. Pure and culture-independent.
/// </summary>
public static partial class MusicVideoMatchScorer
{
    // What counts towards a hit being the official video. No single sign is enough: an upload on the artist's own
    // channel needs the video wording or the right length as well; one from anywhere else needs both.
    private const int OfficialWordingScore = 30;
    private const int VideoWordingScore = 15;
    private const int ArtistChannelScore = 30;
    private const int ArtistInTitleScore = 15;
    private const int CloseLengthScore = 30;
    private const int NearLengthScore = 10;
    private const int ConfidentScore = 60;

    private static readonly TimeSpan CloseLength = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan NearLength = TimeSpan.FromSeconds(60);

    // A hit titled with one of these is another kind of upload, unless the video wanted is titled that way too.
    private static readonly HashSet<string> OtherUploadWords = new(StringComparer.Ordinal)
    {
        "lyric", "lyrics", "audio", "live", "cover", "karaoke", "instrumental", "reaction", "remix", "teaser",
        "trailer", "shorts", "visualizer", "visualiser", "acoustic", "rehearsal", "concert", "parody", "tutorial",
        "slowed", "sped", "nightcore", "fanmade", "choreography", "practice", "behind", "making", "loop", "hour",
    };

    // What an artist's official channel adds to the artist's name: "TaylorSwiftVEVO", "Queen Official",
    // "Official Arctic Monkeys".
    private static readonly string[] ChannelSuffixes = ["vevo", "official", "music", "tv", "band"];
    private static readonly string[] ChannelPrefixes = ["official", "the"];

    /// <summary>The YouTube search that finds a video's official upload: the artist, the song and "official video".</summary>
    public static string SearchQuery(string title, string artist) =>
        $"{artist.Trim()} {SongTitle(title)} official video".TrimStart();

    /// <summary>
    /// The id of the hit that is confidently the official video, or null when none is: better no match, and the
    /// service's preview clip, than the wrong video. <paramref name="duration"/> is the video's length on its
    /// service, or zero when unknown. Among equally good hits the search's own order decides.
    /// </summary>
    public static string? PickBest(IEnumerable<YouTubeCandidate> candidates, string title, string artist, TimeSpan duration)
    {
        var wantedTitle = Words(SongTitle(title));
        if (wantedTitle.Length == 0) return null;
        // Words of the video's own title and artist are never a reason to turn a hit down: "Live Forever", "Audioslave".
        var ownWords = new HashSet<string>(Words(title).Concat(Words(artist)), StringComparer.Ordinal);
        // A credit such as "A & B" is matched whole and by each artist in it.
        var artists = AlbumIdentity.Names(artist).Append(artist).Select(Words).Where(words => words.Length > 0).ToArray();

        YouTubeCandidate? best = null;
        var bestScore = ConfidentScore - 1;
        foreach (var candidate in candidates)
        {
            var score = Score(candidate, wantedTitle, ownWords, artists, duration);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }
        return best?.VideoId;
    }

    private static int Score(YouTubeCandidate candidate, string[] wantedTitle, HashSet<string> ownWords, string[][] artists, TimeSpan duration)
    {
        var words = Words(candidate.Title);
        if (!ContainsPhrase(words, wantedTitle)) return int.MinValue;
        if (words.Any(word => OtherUploadWords.Contains(word) && !ownWords.Contains(word))) return int.MinValue;

        // Another artist's song of the same name is the commonest wrong hit, so the artist must show somewhere.
        var channel = string.Concat(Words(candidate.Channel));
        var onArtistChannel = artists.Any(name => IsChannelOf(channel, string.Concat(name)));
        var namesArtist = artists.Any(name => ContainsPhrase(words, name));
        if (artists.Length > 0 && !onArtistChannel && !namesArtist) return int.MinValue;

        var score = (onArtistChannel ? ArtistChannelScore : 0) + (namesArtist ? ArtistInTitleScore : 0);
        if (duration > TimeSpan.Zero && candidate.Duration > TimeSpan.Zero)
        {
            // A clip of the video, or an hour-long loop of it, is not the video.
            if (candidate.Duration < duration / 2 || candidate.Duration > duration * 2) return int.MinValue;
            var difference = (candidate.Duration - duration).Duration();
            if (difference <= CloseLength) score += CloseLengthScore;
            else if (difference <= NearLength) score += NearLengthScore;
        }

        var hasVideo = words.Contains("video") || words.Contains("mv");
        if (hasVideo && words.Contains("official")) score += OfficialWordingScore;
        else if (hasVideo || words.Contains("official")) score += VideoWordingScore;
        return score;
    }

    // The song's name alone: "Song (feat. Someone) [Remastered]" gives "Song". A title that is all brackets is kept whole.
    private static string SongTitle(string title)
    {
        var bare = Spaces().Replace(Bracketed().Replace(title, " "), " ").Trim();
        return bare.Length > 0 ? bare : title.Trim();
    }

    // Lower-case words of letters and digits, without accents, so "Beyoncé - Déjà Vu" and "beyonce deja vu" compare equal.
    private static string[] Words(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) builder.Append(' ');
        }
        return builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool ContainsPhrase(string[] words, string[] phrase)
    {
        for (var start = 0; start + phrase.Length <= words.Length; start++)
        {
            if (words.AsSpan(start, phrase.Length).SequenceEqual(phrase)) return true;
        }
        return false;
    }

    // Both names are letters and digits run together, so "TaylorSwiftVEVO" is "Taylor Swift" plus a known suffix.
    private static bool IsChannelOf(string channel, string artist) =>
        channel.Length > 0 &&
        (channel == artist ||
         ChannelSuffixes.Any(suffix => channel == artist + suffix) ||
         ChannelPrefixes.Any(prefix => channel == prefix + artist));

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.CultureInvariant)]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
