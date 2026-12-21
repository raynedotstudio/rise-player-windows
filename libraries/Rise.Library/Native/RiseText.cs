using static Rise.Library.Native.RiseInterop;

namespace Rise.Library.Native;

/// <summary>Library search: normalisation and relevance scoring.</summary>
public static class RiseSearch
{
    /// <summary>The search form of <paramref name="text"/>: case-folded, accents and punctuation removed.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        Check(RiseNative.rise_search_normalize(text, out var normalized));
        return TakeString(normalized);
    }

    /// <summary>Relevance of one entry for a normalised query; 0 means no match.</summary>
    public static int ScoreEntry(string? title, string? artist, string? album, string? fileName, string? normalizedLyrics, string normalizedTerm)
    {
        Check(RiseNative.rise_search_score_entry(title, artist, album, fileName, normalizedLyrics, normalizedTerm, out var score));
        return score;
    }

    /// <summary>Whether <paramref name="text"/>, once normalised, contains the normalised query.</summary>
    public static bool Contains(string? text, string normalizedQuery)
    {
        if (string.IsNullOrEmpty(text) || normalizedQuery.Length == 0) return false;
        Check(RiseNative.rise_search_contains(text, normalizedQuery, out var contains));
        return contains;
    }
}

/// <summary>How a pasted link was recognised.</summary>
public enum StreamingLinkService { AppleMusic, Spotify }

/// <summary>
/// A recognised streaming link. For Apple Music, <see cref="Id"/> is the iTunes lookup id (null
/// when the link has none); for Spotify, <see cref="SpotifyKind"/> is track, album, artist or playlist.
/// </summary>
public sealed record StreamingLink(StreamingLinkService Service, string? Id, string? SpotifyKind);

/// <summary>Streaming links and YouTube matching. Networking stays in the caller.</summary>
public static class RiseStreaming
{
    /// <summary>Recognises an Apple Music or Spotify link, or returns null.</summary>
    public static StreamingLink? ParseLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        Check(RiseNative.rise_streaming_parse_link(url, out var json));
        var link = TakeJson(json, RiseJsonContext.Default.StreamingLinkDto);
        return link switch
        {
            null => null,
            { Service: "appleMusic" } => new StreamingLink(StreamingLinkService.AppleMusic, link.LookupId, null),
            { Service: "spotify" } => new StreamingLink(StreamingLinkService.Spotify, link.Id, link.Kind),
            _ => null,
        };
    }

    /// <summary>The tracks in an iTunes lookup response; empty when it is malformed.</summary>
    public static CatalogTrack[] ParseAppleMusicTracks(string json)
    {
        Check(RiseNative.rise_streaming_parse_apple_music_tracks(json, out var tracks));
        return TakeJson(tracks, RiseJsonContext.Default.CatalogTrackArray);
    }

    /// <summary>The tracks carried by a Spotify embed page; empty when it has no readable data.</summary>
    public static CatalogTrack[] ParseSpotifyEmbed(string html)
    {
        Check(RiseNative.rise_streaming_parse_spotify_embed(html, out var tracks));
        return TakeJson(tracks, RiseJsonContext.Default.CatalogTrackArray);
    }

    /// <summary>The tracks in a Spotify embed's <c>__NEXT_DATA__</c> JSON; empty when unreadable.</summary>
    public static CatalogTrack[] ParseSpotifyEntity(string json)
    {
        Check(RiseNative.rise_streaming_parse_spotify_entity(json, out var tracks));
        return TakeJson(tracks, RiseJsonContext.Default.CatalogTrackArray);
    }

    /// <summary>How well a YouTube result matches a track; <see cref="int.MinValue"/> rejects it.</summary>
    public static int ScoreYouTubeCandidate(string trackTitle, long trackDurationMs, string candidateTitle, long candidateDurationMs)
    {
        Check(RiseNative.rise_streaming_score_youtube_candidate(trackTitle, trackDurationMs, candidateTitle, candidateDurationMs, out var score));
        return score;
    }

    /// <summary>Whether two album titles name the same release.</summary>
    public static bool IsSameAlbum(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        Check(RiseNative.rise_streaming_is_same_album(a, b, out var same));
        return same;
    }

    /// <summary>The lowercase letters and digits of <paramref name="text"/>, for cross-service comparison.</summary>
    public static string AlbumMatchKey(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        Check(RiseNative.rise_streaming_album_match_key(text, out var key));
        return TakeString(key);
    }

    /// <summary>Cleans a YouTube title and channel name into a track title and artist.</summary>
    public static (string Title, string Artist) NormalizeYouTubeTrack(string? title, string? author)
    {
        Check(RiseNative.rise_streaming_normalize_youtube_track(title ?? string.Empty, author ?? string.Empty, out var json));
        var track = TakeJson(json, RiseJsonContext.Default.YouTubeTrackDto);
        return (track.Title, track.Artist);
    }
}

/// <summary>Audio CD identification.</summary>
public static class RiseCd
{
    /// <summary>The MusicBrainz disc ID for a table of contents, or "" when it has no audio tracks.</summary>
    public static string MusicBrainzDiscId(int firstTrack, int lastTrack, int leadOutLba,
        IEnumerable<(int Number, int StartLba, int SectorCount, bool IsAudio)> tracks)
    {
        var toc = new CdTocDto(firstTrack, lastTrack, leadOutLba,
            tracks.Select(t => new CdTocTrackDto(t.Number, t.StartLba, t.SectorCount, t.IsAudio)).ToArray());
        Check(RiseNative.rise_cd_musicbrainz_disc_id(Json(toc, RiseJsonContext.Default.CdTocDto), out var id));
        return TakeString(id);
    }
}

/// <summary>Playlist files (M3U, M3U8, PLS, XSPF); the format follows the extension.</summary>
public static class RisePlaylists
{
    /// <summary>Reads a playlist with its entries resolved to openable paths and URLs.</summary>
    /// <exception cref="RiseCoreException">
    /// Unsupported extension, unreadable file, or (<see cref="RiseStatus.NotFound"/>) no entry exists.
    /// </exception>
    public static PlaylistFile Read(string path)
    {
        Check(RiseNative.rise_playlist_read(path, out var json));
        return TakeJson(json, RiseJsonContext.Default.PlaylistFile);
    }

    /// <summary>Writes (atomically replacing) a playlist. The description is kept by XSPF only.</summary>
    public static void Write(string path, IEnumerable<string> entries, string? description = null) =>
        Check(RiseNative.rise_playlist_write(path, Json(entries.ToArray(), RiseJsonContext.Default.StringArray), description));
}

/// <summary>Repeat-mode rules. Modes are 0 = off, 1 = all, 2 = one.</summary>
public static class RiseRepeat
{
    public static byte Next(byte current, bool queueHasMultiple)
    {
        Check(RiseNative.rise_repeat_mode_next(current, queueHasMultiple, out var next));
        return next;
    }
}
