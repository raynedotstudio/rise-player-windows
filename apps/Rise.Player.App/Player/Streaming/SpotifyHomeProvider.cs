using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal sealed class SpotifyHomeProvider : IStreamingHomeProvider
{
    public StreamingProvider Provider => StreamingProvider.Spotify;

    public async Task<StreamingHomeFeed> LoadAsync(ExploreTab tab, StreamingSession? session, CancellationToken cancellationToken = default)
    {
        if (session is not null && !string.IsNullOrWhiteSpace(session.AccessToken) && !session.IsExpired)
        {
            try
            {
                return tab switch
                {
                    ExploreTab.Library => await LoadLibraryAsync(session, cancellationToken).ConfigureAwait(false),
                    ExploreTab.LikedSongs => await LoadLikedSongsAsync(session, cancellationToken).ConfigureAwait(false),
                    _ => await LoadPersonalizedAsync(session, cancellationToken).ConfigureAwait(false)
                };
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
        // The profile query says whether the sign-in still works; the others only add to the page.
        var profileTask = SpotifyPathfinder.QueryAsync(
            session, "profileAttributes", new Dictionary<string, object?>(), cancellationToken, throwOnUnauthorized: true);

        var homeTask = SpotifyPathfinder.QueryAsync(
            session,
            "home",
            new Dictionary<string, object?>
            {
                ["timeZone"] = "UTC",
                ["sp_t"] = "",
                ["facet"] = "",
                ["sectionItemsLimit"] = 10,
                ["homeEndUserIntegration"] = "INTEGRATION_WEB_PLAYER"
            },
            cancellationToken);

        await Task.WhenAll(profileTask, homeTask).ConfigureAwait(false);

        var profile = profileTask.Result is { } profileJson
            ? SpotifyHomeParser.ParsePathfinderProfile(profileJson)
            : null;
        profile ??= Account;

        var sections = homeTask.Result is { } homeJson
            ? SpotifyHomeParser.ParsePathfinderHomeSections(homeJson)
            : Array.Empty<StreamingHomeSection>();

        if (sections.Count == 0)
            return await LoadPublicCatalogAsync("Connected to Spotify, but no personalized items were returned. Showing public catalog.", cancellationToken)
                .ConfigureAwait(false);

        return new StreamingHomeFeed(StreamingProvider.Spotify, profile, sections, IsPersonalized: true);
    }

    private static StreamingAccountProfile Account { get; } = new(StreamingProvider.Spotify, IsSignedIn: true, "Spotify Account", "Signed in");

    private static async Task<StreamingHomeFeed> LoadLibraryAsync(StreamingSession session, CancellationToken cancellationToken)
    {
        var json = await SpotifyPathfinder.QueryAsync(
            session,
            "libraryV3",
            new Dictionary<string, object?>
            {
                ["filters"] = Array.Empty<string>(),
                ["order"] = null,
                ["textFilter"] = "",
                ["features"] = new[] { "LIKED_SONGS", "YOUR_EPISODES" },
                ["limit"] = 50,
                ["offset"] = 0,
                ["flatten"] = false,
                ["expandedFolders"] = Array.Empty<string>(),
                ["folderUri"] = null,
                ["includeFoldersWhenFlattening"] = true
            },
            cancellationToken,
            throwOnUnauthorized: true).ConfigureAwait(false);

        var sections = new List<StreamingHomeSection>();
        if (json is not null)
        {
            var (playlists, albums, artists) = SpotifyHomeParser.ParsePathfinderLibrary(json);
            AddSectionIfAny(sections, "Your Library Playlists", "Saved playlists", StreamingSectionLayout.Grid, playlists, StreamingCardSize.Large);
            AddSectionIfAny(sections, "Saved Albums", "From Your Library", StreamingSectionLayout.Grid, albums, StreamingCardSize.Medium);
            AddSectionIfAny(sections, "Artists You Follow", "From Your Library", StreamingSectionLayout.Grid, artists, StreamingCardSize.Small);
        }
        return Saved(sections);
    }

    private static async Task<StreamingHomeFeed> LoadLikedSongsAsync(StreamingSession session, CancellationToken cancellationToken)
    {
        var json = await SpotifyPathfinder.QueryAsync(
            session,
            "fetchLibraryTracks",
            new Dictionary<string, object?> { ["offset"] = 0, ["limit"] = 50 },
            cancellationToken,
            throwOnUnauthorized: true).ConfigureAwait(false);

        var sections = new List<StreamingHomeSection>();
        if (json is not null)
            AddSectionIfAny(sections, "Liked Songs", "Saved in Your Library", StreamingSectionLayout.TrackList,
                SpotifyHomeParser.ParsePathfinderLibraryTracks(json), StreamingCardSize.Small);
        return Saved(sections);
    }

    private static StreamingHomeFeed Saved(IReadOnlyList<StreamingHomeSection> sections) => new(
        StreamingProvider.Spotify, Account, sections, IsPersonalized: true,
        Notice: sections.Count == 0 ? Strings.Get("Explore_LibraryEmpty.Text") : null);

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
