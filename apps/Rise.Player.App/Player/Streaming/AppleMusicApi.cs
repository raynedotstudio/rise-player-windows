using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>
/// Signed-in calls to the Apple Music API (amp-api.music.apple.com), made with the tokens of the user's
/// music.apple.com web session. Throws <see cref="UnauthorizedAccessException"/> when that session has expired.
/// </summary>
internal static class AppleMusicApi
{
    private const string Host = "https://amp-api.music.apple.com";
    private const string BasePath = "/v1/";

    // A large personal playlist can run to thousands of songs; the queue stops well before that becomes unwieldy.
    private const int MaxTracks = 1000;

    internal static bool IsUsable([NotNullWhen(true)] StreamingSession? session) =>
        session is { AccessToken.Length: > 0, SecondaryToken.Length: > 0, IsExpired: false };

    /// <summary>
    /// The storefront (country catalog) to ask: the signed-in account's, since that is the catalog the account can
    /// play. Without one, <paramref name="fallback"/> (the storefront a link names, say) or the default.
    /// </summary>
    internal static string StorefrontOf(StreamingSession? session, string? fallback = null) =>
        session?.Storefront is { } own && !string.IsNullOrWhiteSpace(own) ? own
        : !string.IsNullOrWhiteSpace(fallback) ? fallback
        : AppleMusicLink.DefaultStorefront;

    internal static IReadOnlyDictionary<string, string> Headers(StreamingSession session) =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Music-User-Token"] = session.SecondaryToken!,
            ["Media-User-Token"] = session.SecondaryToken!,
            ["Accept"] = "application/json",
            ["Origin"] = "https://music.apple.com",
            ["Referer"] = "https://music.apple.com/"
        };

    /// <summary>Gets a path relative to <c>/v1/</c> (or an absolute <c>/v1/...</c> path); null when the request fails.</summary>
    internal static Task<string?> GetAsync(StreamingSession session, string path, CancellationToken cancellationToken = default) =>
        StreamingProviderHttp.TryGetAuthorizedJsonAsync(Url(path), session.AccessToken, Headers(session), cancellationToken);

    /// <summary>
    /// The catalog id of a song or album in the user's library (<paramref name="resources"/> is <c>songs</c> or
    /// <c>albums</c>). Null when the request fails or the item has no catalog match, as an upload has none.
    /// </summary>
    internal static async Task<string?> FindCatalogIdAsync(StreamingSession session, string resources, string libraryId, CancellationToken cancellationToken = default)
    {
        var match = await GetAsync(session, $"me/library/{resources}/{libraryId}/catalog", cancellationToken).ConfigureAwait(false);
        return match is null ? null : AppleMusicApiParser.ParseResourceIds(match).FirstOrDefault();
    }

    /// <summary>The catalog id of the artist with exactly this name; null when none has it or the request fails.</summary>
    internal static async Task<string?> FindArtistIdAsync(StreamingSession session, string storefront, string name, CancellationToken cancellationToken = default)
    {
        var term = Uri.EscapeDataString(name.Trim());
        var json = await GetAsync(session, $"catalog/{storefront}/search?types=artists&limit=5&term={term}", cancellationToken).ConfigureAwait(false);
        return json is null ? null : AppleMusicApiParser.ParseArtistSearch(json, name);
    }

    /// <summary>Reads every page of a song list, up to <see cref="MaxTracks"/> songs.</summary>
    internal static async Task<IReadOnlyList<MusicTrack>> GetAllTracksAsync(StreamingSession session, string path, CancellationToken cancellationToken = default)
    {
        var tracks = new List<MusicTrack>();
        string? next = WithLimit(path);
        while (next is not null && tracks.Count < MaxTracks)
        {
            var json = await GetAsync(session, next, cancellationToken).ConfigureAwait(false);
            if (json is null) break;
            var page = AppleMusicApiParser.ParseTracks(json);
            tracks.AddRange(page.Tracks);
            next = page.Next;
        }
        return tracks.Count > MaxTracks ? tracks.GetRange(0, MaxTracks) : tracks;
    }

    private static string Url(string path) =>
        path.StartsWith(BasePath, StringComparison.Ordinal) ? Host + path : Host + BasePath + path;

    // Album and playlist song lists default to small pages; 100 is the largest page they all accept.
    private static string WithLimit(string path) =>
        path.EndsWith("/tracks", StringComparison.Ordinal) ? path + "?limit=100" : path;
}
