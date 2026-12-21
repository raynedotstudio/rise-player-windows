using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Songs a streaming service recommends after a song, for Smart queue: Spotify's own autoplay radio for the track,
/// or, from Apple Music, the top songs of the artists Apple lists as similar. The service the song comes from is asked
/// first, then any other the user is signed in to. Empty when no signed-in service can recommend anything.
/// </summary>
internal static class SmartQueueRecommender
{
    private const string SpotifyRadioBase = "https://spclient.wg.spotify.com/radio-apollo/v3";
    private const int SimilarArtists = 4;

    internal static async Task<IReadOnlyList<MusicTrack>> RecommendAsync(SongTraits seed, ISet<string> exclude, int count, CancellationToken cancellationToken)
    {
        foreach (var provider in ProvidersFor(seed.Path))
        {
            try
            {
                var tracks = provider == StreamingProvider.Spotify
                    ? await FromSpotifyAsync(seed, exclude, count, cancellationToken).ConfigureAwait(false)
                    : await FromAppleMusicAsync(seed, count, cancellationToken).ConfigureAwait(false);
                var fresh = tracks
                    .Where(track => !exclude.Contains(Traits(track).SongKey))
                    .DistinctBy(track => Traits(track).SongKey)
                    .Take(count)
                    .ToArray();
                if (fresh.Length > 0)
                {
                    AppLog.Append("streaming.log", $"Smart queue: {fresh.Length} songs recommended by {provider}.");
                    return fresh;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                AppLog.Append("streaming.log", $"Smart queue: {provider} couldn't recommend songs: {ex.Message}");
            }
        }
        return Array.Empty<MusicTrack>();
    }

    /// <summary>A recommended song as Smart queue compares songs; it has no path until it is resolved.</summary>
    internal static SongTraits Traits(MusicTrack track) => new("", track.Title, track.Artist, track.Album);

    // Spotify only while its songs can play here; its recommendations would otherwise all be matched elsewhere.
    private static IEnumerable<StreamingProvider> ProvidersFor(string seedPath)
    {
        var spotify = SpotifyPlaybackAvailability.CanPlay && StreamingSessionStore.IsSignedIn(StreamingProvider.Spotify);
        var apple = AppleMusicApi.IsUsable(StreamingSessionStore.Load(StreamingProvider.AppleMusic));
        var order = MediaSource.IsAppleMusic(seedPath)
            ? new[] { StreamingProvider.AppleMusic, StreamingProvider.Spotify }
            : new[] { StreamingProvider.Spotify, StreamingProvider.AppleMusic };
        return order.Where(provider => provider == StreamingProvider.Spotify ? spotify : apple);
    }

    private static async Task<IReadOnlyList<MusicTrack>> FromSpotifyAsync(SongTraits seed, ISet<string> exclude, int count, CancellationToken cancellationToken)
    {
        if (StreamingSessionStore.Load(StreamingProvider.Spotify) is not { } session) return Array.Empty<MusicTrack>();
        var seedId = SpotifyTrackUri.TryGetTrackId(seed.Path, out var id) ? id : await FindSpotifyTrackAsync(seed, session, cancellationToken).ConfigureAwait(false);
        if (seedId is null) return Array.Empty<MusicTrack>();

        // What Spotify plays by itself once a queue ends: its radio for the track.
        var seedUri = SpotifyTrackUri.Create(seedId);
        var headers = SpotifyHomeProvider.CreateWebPlayerHeaders(session);
        var json = await StreamingProviderHttp.TryGetAuthorizedJsonAsync(
                       $"{SpotifyRadioBase}/stations/{seedUri}?autoplay=true&count=20", session.AccessToken, headers, cancellationToken).ConfigureAwait(false)
                   ?? await StreamingProviderHttp.TryGetAuthorizedJsonAsync(
                       $"{SpotifyRadioBase}/tracks/{seedUri}?autoplay=true&count=20&isVideo=false", session.AccessToken, headers, cancellationToken).ConfigureAwait(false);
        if (json is null) return Array.Empty<MusicTrack>();

        var ids = SpotifyRecommendationParser.TrackIds(json, seedId)
            .Where(trackId => !exclude.Contains(SpotifyTrackUri.Create(trackId)))
            // A few extra, as some turn out to be songs already queued from another source.
            .Take(count + 3)
            .ToArray();
        var resolved = await Task.WhenAll(ids.Select(trackId => ResolveSpotifyTrackAsync(trackId, cancellationToken))).ConfigureAwait(false);
        return resolved.OfType<MusicTrack>().ToArray();
    }

    private static async Task<string?> FindSpotifyTrackAsync(SongTraits seed, StreamingSession session, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(seed.Title)) return null;
        var json = await SpotifyHomeProvider.QueryPathfinderAsync(
            "searchDesktop",
            new Dictionary<string, object?>
            {
                ["searchTerm"] = $"{seed.Title} {seed.Artist}".Trim(),
                ["offset"] = 0,
                ["limit"] = 10,
                ["numberOfTopResults"] = 5,
                ["includeAudiobooks"] = false,
                ["includeArtistHasConcertsField"] = false,
                ["includePreReleases"] = false,
                ["includeLocalConcertsField"] = false,
                ["includeAuthors"] = false
            },
            session.AccessToken,
            SpotifyHomeProvider.CreateWebPlayerHeaders(session),
            throwOnUnauthorized: false,
            cancellationToken).ConfigureAwait(false);
        return json is null ? null : SpotifyRecommendationParser.FindTrackId(json, seed.Title, seed.Artist);
    }

    // The track's title, artist and artwork, with its Spotify id so it plays in Spotify's own player.
    private static async Task<MusicTrack?> ResolveSpotifyTrackAsync(string trackId, CancellationToken cancellationToken)
    {
        var collection = await SpotifyResolver.ResolveAsync(SpotifyTrackUri.WebUrl(trackId), cancellationToken).ConfigureAwait(false);
        return collection.Tracks.FirstOrDefault() is { } track ? track with { SpotifyId = trackId } : null;
    }

    private static async Task<IReadOnlyList<MusicTrack>> FromAppleMusicAsync(SongTraits seed, int count, CancellationToken cancellationToken)
    {
        if (StreamingSessionStore.Load(StreamingProvider.AppleMusic) is not { } session || !AppleMusicApi.IsUsable(session))
            return Array.Empty<MusicTrack>();
        var storefront = string.IsNullOrWhiteSpace(session.Storefront) ? AppleMusicLink.DefaultStorefront : session.Storefront;

        var songId = AppleMusicTrackUri.TryGetSongId(seed.Path, out var id) ? id
            : (await AppleMusicResolver.FindTrackAsync(seed.Title, seed.Artist, cancellationToken).ConfigureAwait(false))?.AppleMusicId;
        // Catalog ids are digits; a library song (i.…) has no artist or similar artists to read.
        if (songId is null || songId.Length == 0 || !songId.All(char.IsAsciiDigit)) return Array.Empty<MusicTrack>();

        var songJson = await AppleMusicApi.GetAsync(session, $"catalog/{storefront}/songs/{songId}?include=artists", cancellationToken).ConfigureAwait(false);
        if (songJson is null || AppleMusicApiParser.ParseAlbumArtistId(songJson) is not { } artistId) return Array.Empty<MusicTrack>();

        var similarJson = await AppleMusicApi.GetAsync(session, $"catalog/{storefront}/artists/{artistId}/view/similar-artists?limit={SimilarArtists * 2}", cancellationToken).ConfigureAwait(false);
        var similar = similarJson is null ? Array.Empty<string>() : AppleMusicApiParser.ParseResourceIds(similarJson);
        var artists = similar.OrderBy(_ => Random.Shared.Next()).Take(SimilarArtists).Prepend(artistId).ToArray();

        var topSongs = await Task.WhenAll(artists.Select(async artist =>
        {
            var json = await AppleMusicApi.GetAsync(session, $"catalog/{storefront}/artists/{artist}/view/top-songs?limit=5", cancellationToken).ConfigureAwait(false);
            return json is null ? Array.Empty<MusicTrack>() : AppleMusicApiParser.ParseTracks(json).Tracks.OrderBy(_ => Random.Shared.Next()).ToArray();
        })).ConfigureAwait(false);

        // One song from each similar artist in turn, with one more from the song's own artist, so the queue drifts
        // gently rather than staying on one artist.
        var picks = new List<MusicTrack>();
        for (var round = 0; picks.Count < count + 3 && round < 5; round++)
            foreach (var songs in topSongs.Skip(1).Append(round == 0 ? topSongs[0] : Array.Empty<MusicTrack>()))
                if (round < songs.Length) picks.Add(songs[round]);
        return picks.Where(track => track.AppleMusicId != songId).ToArray();
    }
}
