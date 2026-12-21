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
        if (AppleMusicApi.IsUsable(session))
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
        var headers = AppleMusicApi.Headers(session);

        var storefrontTask = StreamingProviderHttp.TryGetAuthorizedJsonAsync($"{AmpApiBase}/me/storefront", session.AccessToken, headers, cancellationToken);
        var profileTask = SafeGetAuthorizedAsync($"{AmpApiBase}/me/social/profile", session.AccessToken, headers, cancellationToken);
        var recsTask = LoadHomeShelvesAsync(session.AccessToken, headers, cancellationToken);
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

        // Apple Music's own Home comes first, shelf for shelf, in its order and layout, fetched fresh on every refresh.
        var sections = new List<StreamingHomeSection>();
        if (recsTask.Result is { } recsJson)
            sections.AddRange(AppleMusicHomeParser.ParseRecommendations(recsJson, storefront));

        // Library shelves follow, leaving out any that Apple's Home already shows under the same name.
        void AddShelf(string? json, StreamingItemKind? kind, string title, string subtitle, StreamingSectionLayout layout, StreamingCardSize size)
        {
            if (json is null || sections.Any(section => string.Equals(section.Title, title, StringComparison.OrdinalIgnoreCase))) return;
            var items = AppleMusicHomeParser.ParseAmpResources(json, kind, storefront);
            if (items.Count > 0) sections.Add(new StreamingHomeSection(title, subtitle, layout, items, size));
        }
        AddShelf(recentTask.Result, null, "Recently Played", "Jump back in", StreamingSectionLayout.HorizontalCards, StreamingCardSize.Small);
        AddShelf(heavyRotationTask.Result, null, "Heavy Rotation", "Your most played", StreamingSectionLayout.HorizontalCards, StreamingCardSize.Medium);
        AddShelf(playlistsTask.Result, StreamingItemKind.Playlist, "Library Playlists", "Your playlists & mixes", StreamingSectionLayout.Grid, StreamingCardSize.Large);
        AddShelf(albumsTask.Result, StreamingItemKind.Album, "Library Albums", "Added to your library", StreamingSectionLayout.Grid, StreamingCardSize.Medium);
        AddShelf(artistsTask.Result, StreamingItemKind.Artist, "Library Artists", "From your library", StreamingSectionLayout.Grid, StreamingCardSize.Small);
        if (recentTracksTask.Result is not null)
            AddShelf(recentTracksTask.Result, StreamingItemKind.Track, "Recently Played Songs", "Jump back in", StreamingSectionLayout.TrackList, StreamingCardSize.Small);
        else
            AddShelf(songsTask.Result, StreamingItemKind.Track, "Library Songs", "Your saved tracks", StreamingSectionLayout.TrackList, StreamingCardSize.Small);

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

    // The shelves of Apple Music's Home page, as music.apple.com requests them, with the user's library and social
    // shelves included. Falls back to the plain recommendations list when that request is refused.
    private static async Task<string?> LoadHomeShelvesAsync(string token, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
    {
        var home = await SafeGetAuthorizedAsync(
            $"{AmpApiBase}/me/recommendations?name=listen-now&with=friendsMix,library,social&platform=web&l=en-US"
            + "&types=albums,library-albums,library-playlists,playlists,stations,songs,artists",
            token, headers, cancellationToken).ConfigureAwait(false);
        return home ?? await SafeGetAuthorizedAsync($"{AmpApiBase}/me/recommendations?l=en-US", token, headers, cancellationToken).ConfigureAwait(false);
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
