using System;
using System.Buffers;
using System.Diagnostics.CodeAnalysis;

namespace Rise.App.Player;

/// <summary>
/// The queue path of what Spotify plays in full: Spotify's own URI, <c>spotify:track:{id}</c> for a song. An episode of a
/// podcast or a chapter of an audiobook is <c>spotify:episode:{id}</c>, and its id here is <c>episode:{id}</c>.
/// </summary>
public static class SpotifyTrackUri
{
    private const string Prefix = "spotify:track:";
    private const string EpisodePrefix = "spotify:episode:";
    private const string EpisodeMark = "episode:";
    private const int IdLength = 22;

    public static string Create(string trackId) => !IsTrackId(trackId) ? throw new ArgumentException("Not a Spotify track id.", nameof(trackId))
        : IsEpisode(trackId) ? "spotify:" + trackId : Prefix + trackId;

    public static bool IsSpotifyTrack(string? path) => TryGetTrackId(path, out _);

    public static bool TryGetTrackId(string? path, [NotNullWhen(true)] out string? trackId)
    {
        trackId = path is null ? null
            : path.StartsWith(Prefix, StringComparison.Ordinal) ? path[Prefix.Length..]
            : path.StartsWith(EpisodePrefix, StringComparison.Ordinal) ? EpisodeMark + path[EpisodePrefix.Length..]
            : null;
        if (!IsTrackId(trackId) || path!.StartsWith(Prefix, StringComparison.Ordinal) == IsEpisode(trackId)) trackId = null;
        return trackId is not null;
    }

    /// <summary>True for the id of a song, which is 22 letters and digits, or of an episode.</summary>
    public static bool IsTrackId([NotNullWhen(true)] string? id) =>
        id is not null && id.AsSpan(IsEpisode(id) ? EpisodeMark.Length : 0) is { Length: IdLength } bare && !bare.ContainsAnyExcept(Letters);

    public static bool IsEpisode(string id) => id.StartsWith(EpisodeMark, StringComparison.Ordinal);

    private static readonly SearchValues<char> Letters =
        SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    /// <summary>Its page on open.spotify.com, which anyone can open.</summary>
    public static string WebUrl(string trackId) => IsEpisode(trackId)
        ? $"https://open.spotify.com/episode/{trackId[EpisodeMark.Length..]}"
        : $"https://open.spotify.com/track/{trackId}";
}
