using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Asks Spotify what its own web player asks, with the signed-in account's session. Each query is named by a hash
/// that changes when Spotify updates the query. A hash Spotify no longer knows is read again from the web player's
/// scripts, so an update there does not need one here.
/// </summary>
internal static class SpotifyPathfinder
{
    private const string Endpoint = "https://api-partner.spotify.com/pathfinder/v2/query";
    private const string UnknownQuery = "PersistedQueryNotFound";

    private static readonly ConcurrentDictionary<string, string> QueryHashes = new(StringComparer.Ordinal)
    {
        ["profileAttributes"] = "08ffb4730af3746e04a8301396f20875dbbce10c75243803091a9274eacc8ac0",
        ["home"] = "b15801631eddd11480e2ffff75f2e7e68678c3f2fa4e9893829ee6b7dff1ff0b",
        ["libraryV3"] = "83c39c86ce0bd2f045ba068154ef1bf7a75483951fa1c7f1bf28a77b9540f38c",
        ["fetchLibraryTracks"] = "087278b20b743578a6262c2b0b4bcd20d879c503cc359a2285baf083ef944240",
        ["getAlbum"] = "0b6ce3511e1b02e4a40fa95440f992acbe85080eb308af9194322d708fc1914f",
        ["getTrack"] = "e7b1bf4e95cb3d733d48b442f93006e9712fd504e8b88d7a82e6e3bac9306a6b",
        ["fetchPlaylist"] = "5c94045b048151be305a86df3e5c339309cbe07082e2f7975dbf14b055b06e6b",
        ["searchDesktop"] = "dd4baf2c2759133c5422531bda654eadd8363589991778e0496abb8b9d9a40bc",
        ["queryArtistOverview"] = "eafb1620d783ece118e72fbfede2b0064483e029d3c1aafafa1c2de0e25a89e7",
        ["queryArtistDiscographyAll"] = "5e07d323febb57b4a56a42abbf781490e58764aa45feb6e3dc0591564fc56599",
        ["queryArtistPlaylists"] = "54f7e5a5a2af05b7dc98526df376a46c6b15c05440c8dfdc8f6cecb1a807eca7",
        ["queryArtistAppearsOn"] = "9a4bb7a20d6720fe52d7b47bc001cfa91940ddf5e7113761460b4a288d18a4c1",
        ["queryArtistRelatedVideos"] = "7c391a047143eff8a698121b8b55e92cdc2c862f92870f10899bd3ed7d1a9f01"
    };

    // The scripts that define the queries the main script does not: those of the search and artist pages.
    private static readonly string[] PageScripts = ["xpui-routes-search", "xpui-routes-artist"];

    // The web player's page is small; its script is several megabytes and defines the queries all through it, so
    // it has to be read whole.
    private const int MaxPageChars = 2 * 1024 * 1024;
    private const int MaxScriptChars = 16 * 1024 * 1024;

    // The scripts are read at most this often, however many queries Spotify turns down in that time.
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);
    private static long lastRefresh;

    /// <summary>True for a session a query can be sent with.</summary>
    internal static bool IsUsable([NotNullWhen(true)] StreamingSession? session) =>
        session is { AccessToken.Length: > 0, IsExpired: false };

    /// <summary>The headers Spotify's web player sends with every request, besides its access token.</summary>
    internal static Dictionary<string, string> Headers(StreamingSession session)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["app-platform"] = "WebPlayer",
            ["Origin"] = "https://open.spotify.com",
            ["Referer"] = "https://open.spotify.com/"
        };
        if (!string.IsNullOrWhiteSpace(session.SecondaryToken))
            headers["client-token"] = session.SecondaryToken;
        return headers;
    }

    /// <summary>
    /// The JSON answer to a query, or null when it could not be asked. A sign-in Spotify turns down gives null too,
    /// unless <paramref name="throwOnUnauthorized"/> asks to be told.
    /// </summary>
    internal static async Task<string?> QueryAsync(
        StreamingSession session,
        string name,
        IReadOnlyDictionary<string, object?> variables,
        CancellationToken cancellationToken,
        bool throwOnUnauthorized = false)
    {
        var hash = QueryHashes[name];
        try
        {
            var json = await SendAsync(session, name, variables, hash, cancellationToken).ConfigureAwait(false);
            if (json is null || !json.Contains(UnknownQuery, StringComparison.Ordinal)) return json;

            await RefreshHashesAsync(cancellationToken).ConfigureAwait(false);
            if (QueryHashes[name] == hash)
            {
                AppLog.Append("streaming.log", $"Spotify no longer knows the {name} query, and its web player gives no newer one.");
                return null;
            }
            return await SendAsync(session, name, variables, QueryHashes[name], cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException) when (!throwOnUnauthorized)
        {
            return null;
        }
    }

    /// <summary>Searches all of Spotify, giving up to <paramref name="limit"/> results of each kind from <paramref name="offset"/> on.</summary>
    internal static Task<string?> SearchAsync(StreamingSession session, string term, int limit, CancellationToken cancellationToken, int offset = 0) =>
        QueryAsync(
            session,
            "searchDesktop",
            new Dictionary<string, object?>
            {
                ["searchTerm"] = term,
                ["offset"] = offset,
                ["limit"] = limit,
                ["numberOfTopResults"] = 5,
                ["includeAudiobooks"] = false,
                ["includeArtistHasConcertsField"] = false,
                ["includePreReleases"] = false,
                ["includeAlbumPreReleases"] = false,
                ["includeLocalConcertsField"] = false,
                ["includeAuthors"] = false,
                ["includeEpisodeContentRatingsV2"] = false
            },
            cancellationToken);

    private static Task<string?> SendAsync(
        StreamingSession session, string name, IReadOnlyDictionary<string, object?> variables, string hash, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(
            new SpotifyPathfinderRequest(variables, name, new PathfinderExtensionsPayload(new PersistedQueryInfo(1, hash))),
            AppJsonContext.Default.SpotifyPathfinderRequest);
        return StreamingProviderHttp.TryPostAuthorizedJsonAsync(Endpoint, session.AccessToken, body, Headers(session), cancellationToken);
    }

    private static async Task RefreshHashesAsync(CancellationToken cancellationToken)
    {
        await RefreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Queries sent together are turned down together: the first one here reads the scripts for them all.
            if (lastRefresh != 0 && Environment.TickCount64 - lastRefresh < RefreshInterval.TotalMilliseconds) return;

            // Spotify serves its desktop web player, whose scripts name the queries, only to a desktop browser.
            var page = await ReadAsync("https://open.spotify.com/", MaxPageChars, cancellationToken).ConfigureAwait(false);
            if (SpotifyWebPlayerScript.FindMainScript(page) is not { } mainUrl) return;
            var main = await ReadAsync(mainUrl, MaxScriptChars, cancellationToken).ConfigureAwait(false);
            if (main.Length == 0) return;

            var pages = await Task.WhenAll(SpotifyWebPlayerScript.FindPageScripts(main, PageScripts)
                .Select(url => ReadAsync(url, MaxScriptChars, cancellationToken))).ConfigureAwait(false);
            lastRefresh = Environment.TickCount64;

            foreach (var script in pages.Prepend(main))
            {
                foreach (var (name, hash) in SpotifyWebPlayerScript.ReadQueryHashes(script))
                {
                    if (QueryHashes.ContainsKey(name)) QueryHashes[name] = hash;
                }
            }
        }
        finally
        {
            RefreshLock.Release();
        }
    }

    private static async Task<string> ReadAsync(string url, int maxChars, CancellationToken cancellationToken) =>
        await StreamingProviderHttp.TryGetPublicTextAsync(url, maxChars, StreamingHttp.BrowserUserAgent, cancellationToken).ConfigureAwait(false) ?? string.Empty;
}
