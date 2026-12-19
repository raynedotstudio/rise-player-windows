using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

internal sealed class AppleMusicHomeProvider : IStreamingHomeProvider
{
    private const string AmpApiBase = "https://amp-api.music.apple.com/v1";

    public StreamingProvider Provider => StreamingProvider.AppleMusic;

    public async Task<StreamingHomeFeed> LoadHomeAsync(StreamingSession? session, CancellationToken cancellationToken = default)
    {
        if (session is not null &&
            !string.IsNullOrWhiteSpace(session.AccessToken) &&
            !string.IsNullOrWhiteSpace(session.SecondaryToken) &&
            !session.IsExpired)
        {
            try
            {
                return await LoadPersonalizedAsync(session, cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                StreamingSessionStore.Clear(StreamingProvider.AppleMusic);
                return await LoadPublicCatalogAsync(
                    "Your Apple Music session expired. Sign in again to load your personalized Home.",
                    cancellationToken).ConfigureAwait(false);
            }
        }

        return await LoadPublicCatalogAsync(
            "Sign in with Apple Music to load your personalized Listen Now shelves and library.",
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<StreamingHomeFeed> LoadPersonalizedAsync(StreamingSession session, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Music-User-Token"] = session.SecondaryToken!,
            ["Media-User-Token"] = session.SecondaryToken!,
            ["Accept"] = "application/json",
            ["Origin"] = "https://music.apple.com",
            ["Referer"] = "https://music.apple.com/",
        };

        var storefrontTask = StreamingProviderHttp.TryGetAuthorizedJsonAsync($"{AmpApiBase}/me/storefront", session.AccessToken, headers, cancellationToken);
        var profileTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/social/profile", session.AccessToken, headers, cancellationToken);
        var recsTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/recommendations?l=en-US", session.AccessToken, headers, cancellationToken);
        var heavyRotationTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/history/heavy-rotation?limit=12", session.AccessToken, headers, cancellationToken);
        var recentTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/recent/played?limit=12", session.AccessToken, headers, cancellationToken);
        var recentTracksTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/recent/played/tracks?limit=15", session.AccessToken, headers, cancellationToken);
        var playlistsTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/library/playlists?limit=12", session.AccessToken, headers, cancellationToken);
        var albumsTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/library/albums?limit=12", session.AccessToken, headers, cancellationToken);
        var artistsTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/library/artists?limit=12", session.AccessToken, headers, cancellationToken);
        var songsTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/library/songs?limit=15", session.AccessToken, headers, cancellationToken);

        await Task.WhenAll(
            storefrontTask, profileTask, recsTask, heavyRotationTask, recentTask,
            recentTracksTask, playlistsTask, albumsTask, artistsTask, songsTask).ConfigureAwait(false);

        var storefrontCode = storefrontTask.Result is { } sfCodeJson
            ? AppleMusicHomeParser.ParseStorefrontId(sfCodeJson)
            : null;
        var storefront = !string.IsNullOrWhiteSpace(storefrontCode)
            ? storefrontCode
            : (string.IsNullOrWhiteSpace(session.Storefront) ? "us" : session.Storefront);

        var storefrontName = storefrontTask.Result is { } sfJson
            ? AppleMusicHomeParser.ParseStorefrontName(sfJson)
            : null;
        var storefrontSubtitle = !string.IsNullOrWhiteSpace(storefrontName)
            ? storefrontName
            : $"Apple Music ({storefront.ToUpperInvariant()})";

        var profile = profileTask.Result is { } profileJson
            ? AppleMusicHomeParser.ParseSocialProfile(profileJson, storefrontSubtitle)
            : null;
        profile ??= new StreamingAccountProfile(
            StreamingProvider.AppleMusic,
            IsSignedIn: true,
            "Apple Music Account",
            storefrontSubtitle);

        var sections = new List<StreamingHomeSection>();

        if (recsTask.Result is { } recsJson)
            sections.AddRange(AppleMusicHomeParser.ParseRecommendations(recsJson, storefront));

        if (heavyRotationTask.Result is { } heavyJson)
        {
            var heavyItems = AppleMusicHomeParser.ParseAmpResources(heavyJson, storefront: storefront);
            if (heavyItems.Count > 0)
                sections.Add(new StreamingHomeSection("Heavy Rotation", "Your most played", StreamingSectionLayout.HorizontalCards, heavyItems, StreamingCardSize.Medium));
        }

        if (recentTask.Result is { } recentJson)
        {
            var recentItems = AppleMusicHomeParser.ParseAmpResources(recentJson, storefront: storefront);
            if (recentItems.Count > 0)
            {
                // Place Recently Played near the top if recommendations were empty, otherwise after the hero shelf.
                var insertIndex = sections.Count > 0 ? 1 : 0;
                sections.Insert(insertIndex, new StreamingHomeSection(
                    "Recently Played",
                    "Jump back in",
                    StreamingSectionLayout.HorizontalCards,
                    recentItems,
                    StreamingCardSize.Small));
            }
        }

        if (playlistsTask.Result is { } playlistsJson)
        {
            var playlists = AppleMusicHomeParser.ParseAmpResources(playlistsJson, StreamingItemKind.Playlist, storefront);
            if (playlists.Count > 0)
                sections.Add(new StreamingHomeSection("Library Playlists", "Your playlists & mixes", StreamingSectionLayout.Grid, playlists, StreamingCardSize.Large));
        }

        if (albumsTask.Result is { } albumsJson)
        {
            var albums = AppleMusicHomeParser.ParseAmpResources(albumsJson, StreamingItemKind.Album, storefront);
            if (albums.Count > 0)
                sections.Add(new StreamingHomeSection("Library Albums", "Added to your library", StreamingSectionLayout.Grid, albums, StreamingCardSize.Medium));
        }

        if (artistsTask.Result is { } artistsJson)
        {
            var artists = AppleMusicHomeParser.ParseAmpResources(artistsJson, StreamingItemKind.Artist, storefront);
            if (artists.Count > 0)
                sections.Add(new StreamingHomeSection("Library Artists", "From your library", StreamingSectionLayout.Grid, artists, StreamingCardSize.Small));
        }

        if (recentTracksTask.Result is { } recentTracksJson)
        {
            var recentTracks = AppleMusicHomeParser.ParseAmpResources(recentTracksJson, StreamingItemKind.Track, storefront);
            if (recentTracks.Count > 0)
                sections.Add(new StreamingHomeSection("Recently Played Songs", "Jump back in", StreamingSectionLayout.TrackList, recentTracks, StreamingCardSize.Small));
        }
        else if (songsTask.Result is { } songsJson)
        {
            var songs = AppleMusicHomeParser.ParseAmpResources(songsJson, StreamingItemKind.Track, storefront);
            if (songs.Count > 0)
                sections.Add(new StreamingHomeSection("Library Songs", "Your saved tracks", StreamingSectionLayout.TrackList, songs, StreamingCardSize.Small));
        }

        if (sections.Count == 0)
            return await LoadPublicCatalogAsync("Connected to Apple Music, but no personalized shelves were returned. Showing public charts.", cancellationToken)
                .ConfigureAwait(false);

        return new StreamingHomeFeed(StreamingProvider.AppleMusic, profile, sections, IsPersonalized: true);
    }

    private static async Task<StreamingHomeFeed> LoadPublicCatalogAsync(string notice, CancellationToken cancellationToken)
    {
        var albumsTask = StreamingProviderHttp.TryGetPublicJsonAsync(
            "https://rss.marketingtools.apple.com/api/v2/us/music/most-played/15/albums.json",
            cancellationToken);
        var playlistsTask = StreamingProviderHttp.TryGetPublicJsonAsync(
            "https://rss.marketingtools.apple.com/api/v2/us/music/most-played/10/playlists.json",
            cancellationToken);
        var songsTask = StreamingProviderHttp.TryGetPublicJsonAsync(
            "https://rss.marketingtools.apple.com/api/v2/us/music/most-played/15/songs.json",
            cancellationToken);

        await Task.WhenAll(albumsTask, playlistsTask, songsTask).ConfigureAwait(false);

        var sections = new List<StreamingHomeSection>();

        if (albumsTask.Result is { } albumsJson)
        {
            var albums = AppleMusicHomeParser.ParseRssChart(albumsJson, StreamingItemKind.Album);
            if (albums.Count > 0)
            {
                sections.Add(new StreamingHomeSection("Top Picks", "Featured on Apple Music", StreamingSectionLayout.HorizontalCards, albums.Take(6).ToArray(), StreamingCardSize.Large));
                sections.Add(new StreamingHomeSection("Top Albums", "Most played on Apple Music", StreamingSectionLayout.Grid, albums, StreamingCardSize.Medium));
            }
        }

        if (playlistsTask.Result is { } playlistsJson)
        {
            var playlists = AppleMusicHomeParser.ParseRssChart(playlistsJson, StreamingItemKind.Playlist);
            if (playlists.Count > 0)
                sections.Add(new StreamingHomeSection("Featured Playlists", "Curated Apple Music charts", StreamingSectionLayout.HorizontalCards, playlists, StreamingCardSize.Small));
        }

        if (songsTask.Result is { } songsJson)
        {
            var songs = AppleMusicHomeParser.ParseRssChart(songsJson, StreamingItemKind.Track);
            if (songs.Count > 0)
                sections.Add(new StreamingHomeSection("Top Songs", "Apple Music Top 15", StreamingSectionLayout.TrackList, songs, StreamingCardSize.Small));
        }

        return new StreamingHomeFeed(
            StreamingProvider.AppleMusic,
            StreamingAccountProfile.Guest(StreamingProvider.AppleMusic),
            sections,
            IsPersonalized: false,
            Notice: notice);
    }

    private static async Task<string?> SafeGetAuthorizedAsync(
        string url,
        string token,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        try
        {
            return await StreamingProviderHttp.TryGetAuthorizedJsonAsync(url, token, headers, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            // Optional profile endpoints may return 403/404 if the user has no social profile.
            return null;
        }
    }
}
