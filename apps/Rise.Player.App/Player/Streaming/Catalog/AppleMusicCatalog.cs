using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>Apple Music's catalogue, in the storefront of the signed-in account.</summary>
internal sealed class AppleMusicCatalog(StreamingSession session) : IStreamingCatalog
{
    // The most of each kind Apple gives for one request.
    private const int SearchLimit = StreamingCatalog.SearchPageSize;
    private const int AlbumsPerRequest = 20;
    private const int ParallelRequests = 4;
    // Bounds the requests one artist can take, far beyond any real discography.
    private const int MaxPagesPerView = 20;

    private const string TopSongs = "top-songs";
    private const string LatestRelease = "latest-release";
    private const string FullAlbums = "full-albums";
    private const string Singles = "singles";
    private const string LiveAlbums = "live-albums";
    private const string Compilations = "compilation-albums";
    private const string AppearsOn = "appears-on-albums";
    private const string Playlists = "featured-playlists";
    private const string MusicVideos = "top-music-videos";

    private static readonly string ArtistViews = string.Join(',',
        TopSongs, LatestRelease, FullAlbums, Singles, LiveAlbums, Compilations, AppearsOn, Playlists, MusicVideos);

    private readonly string storefront = AppleMusicApi.StorefrontOf(session);

    public StreamingProvider Provider => StreamingProvider.AppleMusic;

    public string CacheKey => $"{StreamingProvider.AppleMusic}:{storefront}";

    public async Task<StreamingSearchResults?> SearchAsync(string term, SearchCategory category, int offset, CancellationToken cancellationToken)
    {
        var types = category switch
        {
            SearchCategory.Songs => "songs",
            SearchCategory.Albums => "albums",
            SearchCategory.Artists => "artists",
            SearchCategory.Videos => "music-videos",
            SearchCategory.Playlists => "playlists",
            _ => "songs,albums,artists,music-videos,playlists",
        };
        var json = await AppleMusicApi.GetAsync(
            session,
            $"catalog/{storefront}/search?types={types}&limit={SearchLimit}&offset={offset}&term={Uri.EscapeDataString(term)}",
            cancellationToken).ConfigureAwait(false);
        if (json is null) return null;
        var results = AppleMusicCatalogParser.ParseSearch(json, storefront);
        Remember(results.Videos);
        return results;
    }

    public async Task<StreamingArtistRef?> FindArtistAsync(string name, CancellationToken cancellationToken) =>
        await AppleMusicApi.FindArtistIdAsync(session, storefront, name, cancellationToken).ConfigureAwait(false) is { } id
            ? new StreamingArtistRef(StreamingProvider.AppleMusic, id, name)
            : null;

    public async Task<StreamingArtistPage?> GetArtistAsync(StreamingArtistRef artist, CancellationToken cancellationToken)
    {
        var json = await AppleMusicApi.GetAsync(session, $"catalog/{storefront}/artists/{artist.Id}?views={ArtistViews}", cancellationToken).ConfigureAwait(false);
        if (json is null || AppleMusicCatalogParser.ParseArtistViews(json, storefront) is not { } views) return null;

        IReadOnlyList<StreamingHomeItem> Start(string view) => views.GetValueOrDefault(view)?.Items ?? [];
        Remember(Start(MusicVideos));
        var start = new StreamingArtistCatalog(artist)
        {
            TopSongs = Start(TopSongs),
            LatestRelease = Start(LatestRelease).FirstOrDefault(),
            Albums = Start(FullAlbums),
            Singles = Start(Singles),
            LiveAlbums = Start(LiveAlbums),
            Compilations = Start(Compilations),
            AppearsOn = Start(AppearsOn),
            Playlists = Start(Playlists),
            MusicVideos = Start(MusicVideos),
        };
        // Top songs is a short list by nature, so what it has further on is never read.
        var hasMore = views.Any(view => view.Key is not (TopSongs or LatestRelease) && view.Value.Next is not null);
        return new StreamingArtistPage(start, hasMore ? ReadWholeAsync(start, views, cancellationToken) : Task.FromResult(start));
    }

    private async Task<StreamingArtistCatalog> ReadWholeAsync(StreamingArtistCatalog start, IReadOnlyDictionary<string, StreamingItemPage> views, CancellationToken cancellationToken)
    {
        Task<IReadOnlyList<StreamingHomeItem>> ReadAll(string view) => ReadToEndAsync(views.GetValueOrDefault(view), cancellationToken);
        var albums = ReadAll(FullAlbums);
        var singles = ReadAll(Singles);
        var live = ReadAll(LiveAlbums);
        var compilations = ReadAll(Compilations);
        var appearsOn = ReadAll(AppearsOn);
        var playlists = ReadAll(Playlists);
        var videos = ReadAll(MusicVideos);
        await Task.WhenAll(albums, singles, live, compilations, appearsOn, playlists, videos).ConfigureAwait(false);

        Remember(videos.Result);
        return start with
        {
            Albums = albums.Result,
            Singles = singles.Result,
            LiveAlbums = live.Result,
            Compilations = compilations.Result,
            AppearsOn = appearsOn.Result,
            Playlists = playlists.Result,
            MusicVideos = videos.Result,
        };
    }

    public async Task<IReadOnlyList<StreamingAlbumSongs>> GetSongsAsync(IReadOnlyList<StreamingHomeItem> releases, CancellationToken cancellationToken)
    {
        var answers = await ThrottledAsync.SelectAsync(releases.Chunk(AlbumsPerRequest).ToArray(), ParallelRequests, async chunk =>
        {
            var ids = string.Join(',', chunk.Select(release => release.Id));
            var json = await AppleMusicApi.GetAsync(session, $"catalog/{storefront}/albums?ids={ids}", cancellationToken).ConfigureAwait(false);
            if (json is null) return [];
            var songs = AppleMusicCatalogParser.ParseAlbumSongs(json, storefront);
            return chunk.Where(release => songs.ContainsKey(release.Id)).Select(release => new StreamingAlbumSongs(release, songs[release.Id])).ToArray();
        }, cancellationToken).ConfigureAwait(false);
        return answers.SelectMany(albums => albums).ToArray();
    }

    // A page that cannot be read ends the list there: what was read is still worth showing.
    private async Task<IReadOnlyList<StreamingHomeItem>> ReadToEndAsync(StreamingItemPage? page, CancellationToken cancellationToken)
    {
        if (page is null) return [];
        var items = new List<StreamingHomeItem>(page.Items);
        for (var read = 1; page.Next is { } next && read < MaxPagesPerView; read++)
        {
            if (await AppleMusicApi.GetAsync(session, next, cancellationToken).ConfigureAwait(false) is not { } json) break;
            page = AppleMusicCatalogParser.ParsePage(json, storefront);
            items.AddRange(page.Items);
        }
        return items;
    }

    // So that playing a video listed here asks Apple nothing more about it.
    private static void Remember(IEnumerable<StreamingHomeItem> videos)
    {
        foreach (var video in videos) AppleMusicVideos.Remember(video);
    }
}
