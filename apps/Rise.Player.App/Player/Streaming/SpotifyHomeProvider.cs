using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

internal sealed partial class SpotifyHomeProvider : IStreamingHomeProvider
{
    private const string PathfinderUrl = "https://api-partner.spotify.com/pathfinder/v2/query";

    private static readonly ConcurrentDictionary<string, string> QueryHashes = new(StringComparer.Ordinal)
    {
        ["profileAttributes"] = "08ffb4730af3746e04a8301396f20875dbbce10c75243803091a9274eacc8ac0",
        ["home"] = "b15801631eddd11480e2ffff75f2e7e68678c3f2fa4e9893829ee6b7dff1ff0b",
        ["libraryV3"] = "83c39c86ce0bd2f045ba068154ef1bf7a75483951fa1c7f1bf28a77b9540f38c",
        ["fetchLibraryTracks"] = "087278b20b743578a6262c2b0b4bcd20d879c503cc359a2285baf083ef944240",
        ["getAlbum"] = "0b6ce3511e1b02e4a40fa95440f992acbe85080eb308af9194322d708fc1914f",
        ["getTrack"] = "e7b1bf4e95cb3d733d48b442f93006e9712fd504e8b88d7a82e6e3bac9306a6b",
        ["fetchPlaylist"] = "9d10e82a075b6d371a5a8161fc8b1b802ca55971d52bb79d127a0251a432c57e",
        // Kept current by RefreshQueryHashesAsync when Spotify changes it.
        ["searchDesktop"] = "fcad5a3e0d5af727fb76966f06971c19cfa2275e6ff7671196753e008611873c"
    };

    private static readonly SemaphoreSlim HashRefreshLock = new(1, 1);

    // The web player's page is small; its script is several megabytes and defines the queries all through it, so
    // it has to be read whole.
    private const int MaxWebPlayerPageChars = 2 * 1024 * 1024;
    private const int MaxWebPlayerScriptChars = 16 * 1024 * 1024;

    // The script is read at most this often, however many queries Spotify turns down in that time.
    private static readonly TimeSpan HashRefreshInterval = TimeSpan.FromMinutes(10);
    private static long lastHashRefresh;

    public StreamingProvider Provider => StreamingProvider.Spotify;

    public async Task<StreamingHomeFeed> LoadHomeAsync(StreamingSession? session, CancellationToken cancellationToken = default)
    {
        if (session is not null && !string.IsNullOrWhiteSpace(session.AccessToken) && !session.IsExpired)
        {
            try
            {
                return await LoadPersonalizedAsync(session, cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                StreamingSessionStore.Clear(StreamingProvider.Spotify);
                return await LoadPublicCatalogAsync(
                    "Your Spotify session expired. Sign in again to load your personalized Home.",
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return await LoadPublicCatalogAsync(
            "Sign in with Spotify to load your personalized Home, playlists, and recently played tracks.",
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<StreamingHomeFeed> LoadPersonalizedAsync(StreamingSession session, CancellationToken cancellationToken)
    {
        var token = session.AccessToken;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["app-platform"] = "WebPlayer",
            ["Origin"] = "https://open.spotify.com",
            ["Referer"] = "https://open.spotify.com/"
        };
        if (!string.IsNullOrWhiteSpace(session.SecondaryToken))
            headers["client-token"] = session.SecondaryToken;

        var profileTask = QueryPathfinderAsync(
            "profileAttributes",
            new Dictionary<string, object?>(),
            token,
            headers,
            throwOnUnauthorized: true,
            cancellationToken);

        var homeTask = QueryPathfinderAsync(
            "home",
            new Dictionary<string, object?>
            {
                ["timeZone"] = "UTC",
                ["sp_t"] = "",
                ["facet"] = "",
                ["sectionItemsLimit"] = 10,
                ["homeEndUserIntegration"] = "INTEGRATION_WEB_PLAYER"
            },
            token,
            headers,
            throwOnUnauthorized: false,
            cancellationToken);

        var libraryTask = QueryPathfinderAsync(
            "libraryV3",
            new Dictionary<string, object?>
            {
                ["filters"] = Array.Empty<string>(),
                ["order"] = null,
                ["textFilter"] = "",
                ["features"] = new[] { "LIKED_SONGS", "YOUR_EPISODES" },
                ["limit"] = 18,
                ["offset"] = 0,
                ["flatten"] = false,
                ["expandedFolders"] = Array.Empty<string>(),
                ["folderUri"] = null,
                ["includeFoldersWhenFlattening"] = true
            },
            token,
            headers,
            throwOnUnauthorized: false,
            cancellationToken);

        var likedTracksTask = QueryPathfinderAsync(
            "fetchLibraryTracks",
            new Dictionary<string, object?>
            {
                ["offset"] = 0,
                ["limit"] = 15
            },
            token,
            headers,
            throwOnUnauthorized: false,
            cancellationToken);

        await Task.WhenAll(profileTask, homeTask, libraryTask, likedTracksTask).ConfigureAwait(false);

        var profile = profileTask.Result is { } profileJson
            ? SpotifyHomeParser.ParsePathfinderProfile(profileJson)
            : null;
        profile ??= new StreamingAccountProfile(StreamingProvider.Spotify, IsSignedIn: true, "Spotify Account", "Signed in");

        var sections = new List<StreamingHomeSection>();

        if (homeTask.Result is { } homeJson)
            sections.AddRange(SpotifyHomeParser.ParsePathfinderHomeSections(homeJson));

        if (libraryTask.Result is { } libraryJson)
        {
            var (playlists, albums, artists) = SpotifyHomeParser.ParsePathfinderLibrary(libraryJson);
            AddSectionIfAny(sections, "Your Library Playlists", "Saved playlists", StreamingSectionLayout.Grid, playlists, StreamingCardSize.Large);
            AddSectionIfAny(sections, "Saved Albums", "From Your Library", StreamingSectionLayout.Grid, albums, StreamingCardSize.Medium);
            AddSectionIfAny(sections, "Artists You Follow", "From Your Library", StreamingSectionLayout.Grid, artists, StreamingCardSize.Small);
        }

        if (likedTracksTask.Result is { } likedJson)
        {
            var tracks = SpotifyHomeParser.ParsePathfinderLibraryTracks(likedJson);
            AddSectionIfAny(sections, "Liked Songs", "Saved in Your Library", StreamingSectionLayout.TrackList, tracks, StreamingCardSize.Small);
        }

        if (sections.Count == 0)
            return await LoadPublicCatalogAsync("Connected to Spotify, but no personalized items were returned. Showing public catalog.", cancellationToken)
                .ConfigureAwait(false);

        return new StreamingHomeFeed(StreamingProvider.Spotify, profile, sections, IsPersonalized: true);
    }

    internal static Dictionary<string, string> CreateWebPlayerHeaders(StreamingSession session)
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

    internal static async Task<string?> QueryPathfinderAsync(
        string operationName,
        IReadOnlyDictionary<string, object?> variables,
        string token,
        IReadOnlyDictionary<string, string> headers,
        bool throwOnUnauthorized,
        CancellationToken cancellationToken)
    {
        if (!QueryHashes.TryGetValue(operationName, out var hash))
            return null;

        var json = await SendPathfinderQueryAsync(operationName, variables, hash, token, headers, throwOnUnauthorized, cancellationToken)
            .ConfigureAwait(false);

        if (json is not null && json.Contains("PersistedQueryNotFound", StringComparison.Ordinal))
        {
            if (await RefreshQueryHashesAsync(cancellationToken).ConfigureAwait(false) &&
                QueryHashes.TryGetValue(operationName, out var updatedHash) &&
                !string.Equals(updatedHash, hash, StringComparison.Ordinal))
            {
                json = await SendPathfinderQueryAsync(operationName, variables, updatedHash, token, headers, throwOnUnauthorized, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return json;
    }

    private static async Task<string?> SendPathfinderQueryAsync(
        string operationName,
        IReadOnlyDictionary<string, object?> variables,
        string sha256Hash,
        string token,
        IReadOnlyDictionary<string, string> headers,
        bool throwOnUnauthorized,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(
            new SpotifyPathfinderRequest(
                variables,
                operationName,
                new PathfinderExtensionsPayload(new PersistedQueryInfo(1, sha256Hash))),
            AppJsonContext.Default.SpotifyPathfinderRequest);

        try
        {
            return await StreamingProviderHttp.TryPostAuthorizedJsonAsync(
                PathfinderUrl,
                token,
                payload,
                headers,
                cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            if (throwOnUnauthorized) throw;
            return null;
        }
    }

    private static async Task<bool> RefreshQueryHashesAsync(CancellationToken cancellationToken)
    {
        await HashRefreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Queries sent together are turned down together: the first one here reads the script for them all.
            if (lastHashRefresh != 0 && Environment.TickCount64 - lastHashRefresh < HashRefreshInterval.TotalMilliseconds)
                return true;

            // Spotify serves its desktop web player, whose script names the queries, only to a desktop browser.
            var html = await StreamingProviderHttp.TryGetPublicTextAsync(
                "https://open.spotify.com/", MaxWebPlayerPageChars, StreamingHttp.BrowserUserAgent, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(html)) return false;

            var match = WebPlayerBundleRegex().Match(html);
            if (!match.Success) return false;

            var bundleJs = await StreamingProviderHttp.TryGetPublicTextAsync(
                match.Value, MaxWebPlayerScriptChars, StreamingHttp.BrowserUserAgent, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(bundleJs)) return false;
            lastHashRefresh = Environment.TickCount64;

            var updated = false;
            foreach (var op in QueryHashes.Keys.ToArray())
            {
                var hashMatch = Regex.Match(bundleJs, $"\"{Regex.Escape(op)}\",\"(?:query|mutation)\",\"([0-9a-f]{{64}})\"");
                if (hashMatch.Success)
                {
                    QueryHashes[op] = hashMatch.Groups[1].Value;
                    updated = true;
                }
            }
            return updated;
        }
        finally
        {
            HashRefreshLock.Release();
        }
    }

    [GeneratedRegex(@"https://open\.spotifycdn\.com/cdn/build/web-player/web-player\.[^""'\s]+\.js")]
    private static partial Regex WebPlayerBundleRegex();

    private static async Task<StreamingHomeFeed> LoadPublicCatalogAsync(string notice, CancellationToken cancellationToken)
    {
        var albumsTask = StreamingProviderHttp.TryGetPublicJsonAsync(
            "https://rss.marketingtools.apple.com/api/v2/us/music/most-played/15/albums.json",
            cancellationToken);
        var songsTask = StreamingProviderHttp.TryGetPublicJsonAsync(
            "https://rss.marketingtools.apple.com/api/v2/us/music/most-played/15/songs.json",
            cancellationToken);

        await Task.WhenAll(albumsTask, songsTask).ConfigureAwait(false);

        var sections = new List<StreamingHomeSection>();

        if (albumsTask.Result is { } albumsJson)
        {
            var albums = AppleMusicHomeParser.ParseRssChart(albumsJson, StreamingItemKind.Album)
                .Select(item => item with { Provider = StreamingProvider.Spotify })
                .ToArray();

            AddSectionIfAny(sections, "Jump back in", "Quick picks", StreamingSectionLayout.HorizontalCards, albums.Take(6).ToArray(), StreamingCardSize.Small);
            AddSectionIfAny(sections, "Popular albums", "Trending releases", StreamingSectionLayout.Grid, albums.Skip(6).ToArray(), StreamingCardSize.Large);
            AddSectionIfAny(sections, "Recommended for today", "Public catalog preview", StreamingSectionLayout.Grid, albums, StreamingCardSize.Medium);
        }

        if (songsTask.Result is { } songsJson)
        {
            var tracks = AppleMusicHomeParser.ParseRssChart(songsJson, StreamingItemKind.Track)
                .Select(item => item with { Provider = StreamingProvider.Spotify })
                .ToArray();

            AddSectionIfAny(sections, "Top tracks", "Trending songs", StreamingSectionLayout.TrackList, tracks, StreamingCardSize.Small);
        }

        return new StreamingHomeFeed(
            StreamingProvider.Spotify,
            StreamingAccountProfile.Guest(StreamingProvider.Spotify),
            sections,
            IsPersonalized: false,
            Notice: notice);
    }

    private static void AddSectionIfAny(
        ICollection<StreamingHomeSection> sections,
        string title,
        string? subtitle,
        StreamingSectionLayout layout,
        IReadOnlyList<StreamingHomeItem> items,
        StreamingCardSize cardSize)
    {
        if (items.Count > 0)
            sections.Add(new StreamingHomeSection(title, subtitle, layout, items, cardSize));
    }
}
