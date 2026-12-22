using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

internal sealed class SpotifyHomeProvider : IStreamingHomeProvider
{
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

        var libraryTask = SpotifyPathfinder.QueryAsync(
            session,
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
            cancellationToken);

        var likedTracksTask = SpotifyPathfinder.QueryAsync(
            session,
            "fetchLibraryTracks",
            new Dictionary<string, object?> { ["offset"] = 0, ["limit"] = 15 },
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
