using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>Spotify's catalogue, as its web player reads it for the signed-in account.</summary>
internal sealed class SpotifyCatalog(StreamingSession session) : IStreamingCatalog
{
    // The page sizes the web player itself asks for.
    private const int ReleasesPerPage = 20;
    private const int VideosPerPage = 20;
    private const int MaxReleases = 500;
    private const int ParallelRequests = 4;

    public StreamingProvider Provider => StreamingProvider.Spotify;

    public string CacheKey => nameof(StreamingProvider.Spotify);

    public async Task<StreamingSearchResults?> SearchAsync(string term, SearchCategory category, int offset, CancellationToken cancellationToken) =>
        await SpotifyPathfinder.SearchAsync(session, term, StreamingCatalog.SearchPageSize, cancellationToken, offset).ConfigureAwait(false) is { } json
            ? SpotifySearchParser.ParseSearch(json)
            : null;

    public async Task<StreamingArtistRef?> FindArtistAsync(string name, CancellationToken cancellationToken)
    {
        var results = await SearchAsync(name, SearchCategory.All, offset: 0, cancellationToken).ConfigureAwait(false);
        var artist = results?.Artists.FirstOrDefault(found => string.Equals(found.Title.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
        return artist is null ? null : new StreamingArtistRef(StreamingProvider.Spotify, artist.Id, artist.Title);
    }

    public async Task<StreamingArtistPage?> GetArtistAsync(StreamingArtistRef artist, CancellationToken cancellationToken)
    {
        var uri = $"spotify:artist:{artist.Id}";
        var overview = SpotifyPathfinder.QueryAsync(session, "queryArtistOverview", new Dictionary<string, object?>
        {
            ["uri"] = uri,
            ["locale"] = "",
            ["preReleaseV2"] = false,
            ["includeMusicVideoPreviews"] = false
        }, cancellationToken);
        var releases = GetReleasesAsync(uri, artist.Name, cancellationToken);
        var playlists = SpotifyPathfinder.QueryAsync(session, "queryArtistPlaylists", new Dictionary<string, object?> { ["uri"] = uri }, cancellationToken);
        var appearsOn = SpotifyPathfinder.QueryAsync(session, "queryArtistAppearsOn", new Dictionary<string, object?> { ["uri"] = uri }, cancellationToken);
        var videos = SpotifyPathfinder.QueryAsync(session, "queryArtistRelatedVideos", new Dictionary<string, object?>
        {
            ["uri"] = uri,
            ["showMapped"] = true,
            ["showUnmapped"] = false,
            ["limit"] = VideosPerPage,
            ["offset"] = 0
        }, cancellationToken);

        var json = await overview.ConfigureAwait(false);
        if (json is null || SpotifyArtistParser.ParseOverview(json, artist) is not { } start) return null;
        return new StreamingArtistPage(start, JoinAsync(start, releases, playlists, appearsOn, videos));
    }

    private static async Task<StreamingArtistCatalog> JoinAsync(StreamingArtistCatalog start, Task<IReadOnlyList<SpotifyRelease>> releases,
        Task<string?> playlists, Task<string?> appearsOn, Task<string?> videos)
    {
        await Task.WhenAll(releases, playlists, appearsOn, videos).ConfigureAwait(false);

        // The overview has the start of each section, which stands when the section's own query gives nothing.
        static IReadOnlyList<StreamingHomeItem> Fuller(string? json, Func<string, IReadOnlyList<StreamingHomeItem>> parse, IReadOnlyList<StreamingHomeItem> first) =>
            json is not null && parse(json) is { Count: > 0 } whole ? whole : first;
        IReadOnlyList<StreamingHomeItem> OfType(SpotifyReleaseType type) =>
            releases.Result.Where(release => release.Type == type).Select(release => release.Item).ToArray();

        return start with
        {
            Albums = OfType(SpotifyReleaseType.Album),
            Singles = OfType(SpotifyReleaseType.Single),
            Compilations = OfType(SpotifyReleaseType.Compilation),
            Playlists = Fuller(playlists.Result, SpotifyArtistParser.ParsePlaylists, start.Playlists),
            AppearsOn = Fuller(appearsOn.Result, SpotifyArtistParser.ParseAppearsOn, start.AppearsOn),
            MusicVideos = Fuller(videos.Result, SpotifyArtistParser.ParseMusicVideos, start.MusicVideos),
        };
    }

    public async Task<IReadOnlyList<StreamingAlbumSongs>> GetSongsAsync(IReadOnlyList<StreamingHomeItem> releases, CancellationToken cancellationToken)
    {
        var albums = await ThrottledAsync.SelectAsync(releases, ParallelRequests, async release =>
            new StreamingAlbumSongs(release, await SpotifyResolver.GetAlbumSongsAsync(release.Id, session, cancellationToken).ConfigureAwait(false)),
            cancellationToken).ConfigureAwait(false);
        return albums.Where(album => album.Songs.Count > 0).ToArray();
    }

    // The first page says how many releases there are, so the others are read together.
    private async Task<IReadOnlyList<SpotifyRelease>> GetReleasesAsync(string uri, string artistName, CancellationToken cancellationToken)
    {
        async Task<SpotifyReleasePage> ReadAsync(int offset)
        {
            var json = await SpotifyPathfinder.QueryAsync(session, "queryArtistDiscographyAll", new Dictionary<string, object?>
            {
                ["uri"] = uri,
                ["offset"] = offset,
                ["limit"] = ReleasesPerPage,
                ["order"] = "DATE_DESC"
            }, cancellationToken).ConfigureAwait(false);
            return json is null ? SpotifyReleasePage.Empty : SpotifyArtistParser.ParseReleases(json, artistName);
        }

        var first = await ReadAsync(0).ConfigureAwait(false);
        var offsets = new List<int>();
        for (var offset = ReleasesPerPage; offset < Math.Min(first.TotalCount, MaxReleases); offset += ReleasesPerPage) offsets.Add(offset);
        var rest = await ThrottledAsync.SelectAsync(offsets, ParallelRequests, ReadAsync, cancellationToken).ConfigureAwait(false);
        return first.Releases.Concat(rest.SelectMany(page => page.Releases)).ToArray();
    }
}
