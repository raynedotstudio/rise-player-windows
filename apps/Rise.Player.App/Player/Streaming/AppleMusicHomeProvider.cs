using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

internal sealed class AppleMusicHomeProvider : IStreamingHomeProvider
{
    public StreamingProvider Provider => StreamingProvider.AppleMusic;

    public async Task<StreamingHomeFeed> LoadAsync(ExploreTab tab, StreamingSession? session, CancellationToken cancellationToken = default)
    {
        var signedIn = AppleMusicApi.IsUsable(session) ? session : null;
        if (tab is ExploreTab.New or ExploreTab.Radio or ExploreTab.Charts)
            return await LoadPageAsync(tab, signedIn, cancellationToken).ConfigureAwait(false);

        if (signedIn is null)
            return await LoadPublicCatalogAsync(Strings.Get("Explore_SignInApple.Text"), cancellationToken).ConfigureAwait(false);
        try
        {
            return tab == ExploreTab.Library
                ? await LoadLibraryAsync(signedIn, cancellationToken).ConfigureAwait(false)
                : await LoadListenNowAsync(signedIn, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            StreamingSessionStore.Clear(StreamingProvider.AppleMusic);
            return await LoadPublicCatalogAsync(Strings.Get("Explore_ExpiredApple.Text"), cancellationToken).ConfigureAwait(false);
        }
    }

    // New, Radio and Top Charts are the same for everyone, so they are read from Apple's own public pages, which list
    // the shelves as music.apple.com shows them. The page is the signed-in account's country's, whose songs it can play.
    private static async Task<StreamingHomeFeed> LoadPageAsync(ExploreTab tab, StreamingSession? session, CancellationToken cancellationToken)
    {
        var storefront = AppleMusicApi.StorefrontOf(session, RegionInfo.CurrentRegion.TwoLetterISORegionName.ToLowerInvariant());
        var stationTask = tab == ExploreTab.Radio && session is not null
            ? LoadPersonalStationAsync(session, storefront, cancellationToken)
            : Task.FromResult<StreamingHomeSection?>(null);

        var shelves = await ReadPageAsync(tab, storefront).ConfigureAwait(false);
        if (shelves.Count == 0 && storefront != AppleMusicLink.DefaultStorefront)
            shelves = await ReadPageAsync(tab, AppleMusicLink.DefaultStorefront).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var sections = new List<StreamingHomeSection>();
        if (await stationTask.ConfigureAwait(false) is { } station) sections.Add(station);
        sections.AddRange(shelves);
        return new StreamingHomeFeed(StreamingProvider.AppleMusic, StreamingAccountProfile.Guest(StreamingProvider.AppleMusic), sections,
            IsPersonalized: false, Notice: sections.Count == 0 ? Strings.Get("Explore_Unavailable.Text") : null);
    }

    private static async Task<IReadOnlyList<StreamingHomeSection>> ReadPageAsync(ExploreTab tab, string storefront)
    {
        var page = tab switch { ExploreTab.New => "new", ExploreTab.Radio => "radio", _ => "new/top-charts" };
        var html = await AppleMusicPages.DownloadAsync(new Uri($"https://music.apple.com/{storefront}/{page}"), RequestPriority.Page).ConfigureAwait(false);
        return html is null
            ? Array.Empty<StreamingHomeSection>()
            : AppleMusicBrowseParser.Parse(html, new AppleMusicShelfTitles(
                Strings.Get("Explore_Featured.Text"), Strings.Get("Explore_LiveRadio.Text"), Strings.Get("Explore_RadioEpisodes.Text")));
    }

    // The listener's own station, which plays without end from what they like.
    private static async Task<StreamingHomeSection?> LoadPersonalStationAsync(StreamingSession session, string storefront, CancellationToken cancellationToken)
    {
        var json = await SafeGetAsync(session, $"catalog/{storefront}/stations?filter[identity]=personal", cancellationToken).ConfigureAwait(false);
        if (json is null) return null;
        var stations = AppleMusicHomeParser.ParseAmpResources(json, StreamingItemKind.Station, storefront);
        return stations.Count == 0 ? null
            : new StreamingHomeSection(Strings.Get("Explore_YourStation.Text"), null, StreamingSectionLayout.HorizontalCards, stations, StreamingCardSize.Large);
    }

    // Apple Music's own Home, shelf for shelf, in its order and layout, then what was played lately.
    private static async Task<StreamingHomeFeed> LoadListenNowAsync(StreamingSession session, CancellationToken cancellationToken)
    {
        var storefront = AppleMusicApi.StorefrontOf(session);
        // The one request that says whether the sign-in still works; the others only add to the page.
        var recentTask = AppleMusicApi.GetAsync(session, "me/recent/played?limit=10", cancellationToken);
        var shelvesTask = LoadHomeShelvesAsync(session, cancellationToken);
        var heavyRotationTask = SafeGetAsync(session, "me/history/heavy-rotation?limit=10", cancellationToken);
        var recentTracksTask = SafeGetAsync(session, "me/recent/played/tracks?limit=15", cancellationToken);
        await Task.WhenAll(recentTask, shelvesTask, heavyRotationTask, recentTracksTask).ConfigureAwait(false);

        var sections = new List<StreamingHomeSection>();
        if (shelvesTask.Result is { } shelves)
            sections.AddRange(AppleMusicHomeParser.ParseRecommendations(shelves, storefront));
        AddShelf(sections, recentTask.Result, null, "Recently Played", "Jump back in", StreamingSectionLayout.HorizontalCards, StreamingCardSize.Small, storefront);
        AddShelf(sections, heavyRotationTask.Result, null, "Heavy Rotation", "Your most played", StreamingSectionLayout.HorizontalCards, StreamingCardSize.Medium, storefront);
        AddShelf(sections, recentTracksTask.Result, StreamingItemKind.Track, "Recently Played Songs", "Jump back in", StreamingSectionLayout.TrackList, StreamingCardSize.Small, storefront);
        return sections.Count == 0
            ? await LoadPublicCatalogAsync(Strings.Get("Explore_NothingPersonal.Text"), cancellationToken).ConfigureAwait(false)
            : Personal(sections);
    }

    private static async Task<StreamingHomeFeed> LoadLibraryAsync(StreamingSession session, CancellationToken cancellationToken)
    {
        var storefront = AppleMusicApi.StorefrontOf(session);
        var playlistsTask = AppleMusicApi.GetAsync(session, "me/library/playlists?limit=25", cancellationToken);
        var albumsTask = SafeGetAsync(session, "me/library/albums?limit=25&sort=-dateAdded", cancellationToken);
        var artistsTask = SafeGetAsync(session, "me/library/artists?limit=25", cancellationToken);
        var songsTask = SafeGetAsync(session, "me/library/songs?limit=25&sort=-dateAdded", cancellationToken);
        await Task.WhenAll(playlistsTask, albumsTask, artistsTask, songsTask).ConfigureAwait(false);

        var sections = new List<StreamingHomeSection>();
        AddShelf(sections, playlistsTask.Result, StreamingItemKind.Playlist, "Library Playlists", "Your playlists & mixes", StreamingSectionLayout.Grid, StreamingCardSize.Large, storefront);
        AddShelf(sections, albumsTask.Result, StreamingItemKind.Album, "Library Albums", "Added to your library", StreamingSectionLayout.Grid, StreamingCardSize.Medium, storefront);
        AddShelf(sections, artistsTask.Result, StreamingItemKind.Artist, "Library Artists", "From your library", StreamingSectionLayout.Grid, StreamingCardSize.Small, storefront);
        AddShelf(sections, songsTask.Result, StreamingItemKind.Track, "Library Songs", "Your saved tracks", StreamingSectionLayout.TrackList, StreamingCardSize.Small, storefront);
        return Personal(sections, sections.Count == 0 ? Strings.Get("Explore_LibraryEmpty.Text") : null);
    }

    private static StreamingHomeFeed Personal(IReadOnlyList<StreamingHomeSection> sections, string? notice = null) => new(
        StreamingProvider.AppleMusic,
        new StreamingAccountProfile(StreamingProvider.AppleMusic, IsSignedIn: true, "Apple Music"),
        sections,
        IsPersonalized: true,
        notice);

    // Leaves out a shelf that Apple's Home already shows under the same name.
    private static void AddShelf(List<StreamingHomeSection> sections, string? json, StreamingItemKind? kind, string title, string subtitle,
        StreamingSectionLayout layout, StreamingCardSize size, string storefront)
    {
        if (json is null || sections.Any(section => string.Equals(section.Title, title, StringComparison.OrdinalIgnoreCase))) return;
        var items = AppleMusicHomeParser.ParseAmpResources(json, kind, storefront);
        if (items.Count > 0) sections.Add(new StreamingHomeSection(title, subtitle, layout, items, size));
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
    // shelves included. No language is asked for: Apple refuses one the account's country does not offer (en-US in the
    // UK) and otherwise answers in the country's own. Falls back to the plain recommendations list when that request is refused.
    private static async Task<string?> LoadHomeShelvesAsync(StreamingSession session, CancellationToken cancellationToken)
    {
        var home = await SafeGetAsync(session,
            "me/recommendations?name=listen-now&with=friendsMix,library,social&platform=web"
            + "&types=albums,library-albums,library-playlists,playlists,stations,songs,artists",
            cancellationToken).ConfigureAwait(false);
        return home ?? await SafeGetAsync(session, "me/recommendations", cancellationToken).ConfigureAwait(false);
    }

    // For requests that only add to a page: some are refused for accounts without the feature behind them.
    private static async Task<string?> SafeGetAsync(StreamingSession session, string path, CancellationToken cancellationToken)
    {
        try
        {
            return await AppleMusicApi.GetAsync(session, path, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
