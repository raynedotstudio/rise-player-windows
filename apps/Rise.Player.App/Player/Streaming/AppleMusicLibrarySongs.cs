using System;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Finds the catalog song behind a song in the listener's Apple Music library, so it can be played and its album and
/// artist opened. Answers are kept for the session.
/// </summary>
internal static class AppleMusicLibrarySongs
{
    private static readonly SessionLookupCache<string> Found = new();

    /// <summary>
    /// The catalog id of a library song: the one Apple names, or else the same recording found by searching the
    /// account's storefront. Null when there is none, as for the listener's own upload.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The sign-in has expired.</exception>
    internal static Task<string?> FindCatalogIdAsync(StreamingSession session, string libraryId, CancellationToken cancellationToken = default) =>
        Found.GetOrAddAsync(libraryId, () => LookUpAsync(session, libraryId), cancellationToken);

    private static async Task<string?> LookUpAsync(StreamingSession session, string libraryId)
    {
        var json = await AppleMusicApi.GetAsync(session, $"me/library/songs/{libraryId}?include=catalog").ConfigureAwait(false);
        var song = json is null ? null : AppleMusicSongMatcher.ParseLibrarySong(json);
        if (song?.AppleMusicId is { } named && AppleMusicLink.IsNumeric(named)) return named;

        // A song in a playlist but not added to the library has an id the library does not answer to; what the
        // playlist said about it is enough to search with.
        if (song is null && RemoteTrackRegistry.TryGet(AppleMusicTrackUri.Create(libraryId), out var known))
            song = new MusicTrack(known.Title, known.Artist, known.Album, known.ArtworkUrl, null, TimeSpan.Zero);
        if (song is null) return null;

        var term = Uri.EscapeDataString(AppleMusicSongMatcher.SearchTerm(song));
        var results = await AppleMusicApi.GetAsync(session, $"catalog/{AppleMusicApi.StorefrontOf(session)}/search?types=songs&limit=25&term={term}").ConfigureAwait(false);
        var match = results is null ? null : AppleMusicSongMatcher.FindSame(song, AppleMusicSongMatcher.ParseSongSearch(results));
        AppLog.Append("streaming.log", match is null
            ? $"Library song {libraryId} has no match in the catalog."
            : $"Library song {libraryId} plays as catalog song {match}.");
        return match;
    }
}
