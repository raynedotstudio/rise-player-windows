using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using static Rise.App.Player.CoreCall;

namespace Rise.App.Player;

/// <summary>
/// The queue path of a Spotify track played in full by Spotify's own web player: Spotify's own track URI,
/// <c>spotify:track:{id}</c>.
/// </summary>
public static class SpotifyTrackUri
{
    private const string Prefix = "spotify:track:";
    private const int IdLength = 22;

    public static string Create(string trackId) =>
        IsTrackId(trackId) ? Prefix + trackId : throw new ArgumentException("Not a Spotify track id.", nameof(trackId));

    public static bool IsSpotifyTrack(string? path) => TryGetTrackId(path, out _);

    public static bool TryGetTrackId(string? path, [NotNullWhen(true)] out string? trackId)
    {
        trackId = null;
        if (path is null || !path.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var candidate = path[Prefix.Length..];
        if (!IsTrackId(candidate)) return false;
        trackId = candidate;
        return true;
    }

    /// <summary>True for a Spotify track id: 22 letters and digits.</summary>
    public static bool IsTrackId([NotNullWhen(true)] string? id) =>
        id is { Length: IdLength } && id.All(char.IsAsciiLetterOrDigit);

    /// <summary>The track's page on open.spotify.com, which anyone can open.</summary>
    public static string WebUrl(string trackId) => $"https://open.spotify.com/track/{trackId}";
}
