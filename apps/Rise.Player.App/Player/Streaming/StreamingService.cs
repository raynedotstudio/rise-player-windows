using System;
using Rise.App.Player.Services;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

internal sealed record MusicCollection(IReadOnlyList<MusicTrack> Tracks, string? Error)
{
    internal static MusicCollection Success(IReadOnlyList<MusicTrack> tracks) => new(tracks, null);

    internal static MusicCollection Failure(string error) => new(Array.Empty<MusicTrack>(), error);
}

/// <summary>
/// The playback side's view of remote track metadata. Kept narrow so the mpv service does not
/// depend on the streaming resolvers or the view model.
/// </summary>
internal interface IRemoteTrackLookup
{
    bool TryGet(string path, out RemoteTrackInfo info);
    byte[]? GetCachedArtwork(string path);
}

/// <summary>
/// Everything the player needs from online music services. The view model talks only to this
/// contract, so the streaming implementation can be replaced or moved into an extension later.
/// </summary>
internal interface IStreamingService : IRemoteTrackLookup
{
    bool IsYouTubeResolverAvailable { get; }
    bool IsCollectionLink(string url);
    Task<MusicCollection> ResolveCollectionAsync(string url, CancellationToken cancellationToken = default);
    Task<string?> ResolvePlayableUrlAsync(MusicTrack track, CancellationToken cancellationToken = default);
    /// <summary>
    /// Another source for a song queued to play in a service's own player that cannot play it here (a Spotify track
    /// without Premium, say): its Apple Music song, YouTube Music match or preview. Null when there is none.
    /// </summary>
    Task<string?> ResolveFallbackUrlAsync(string path, CancellationToken cancellationToken = default);
    /// <summary>A service playlist's description and artwork, or null when the service offers none.</summary>
    Task<StreamingPlaylistDetails?> GetPlaylistDetailsAsync(string url, CancellationToken cancellationToken = default);
    Task<RemoteTrackInfo?> GetMetadataAsync(string url, CancellationToken cancellationToken = default);
    Task<byte[]?> GetArtworkAsync(string path, CancellationToken cancellationToken = default);
    Task<StreamResolver.ResolvedStream> ResolveDirectStreamAsync(string url, CancellationToken cancellationToken = default);
    /// <summary>A still-usable direct stream behind a YouTube link, without waiting; null when none is ready.</summary>
    DirectStream? CachedDirectAudio(string watchUrl);
    /// <summary>The direct audio stream behind a YouTube link, extracted now if needed. Null when it cannot be.</summary>
    Task<DirectStream?> ResolveDirectAudioAsync(string watchUrl, CancellationToken cancellationToken = default);
    /// <summary>Drops a direct stream that failed to play.</summary>
    void ForgetDirectAudio(string watchUrl);
    /// <summary>
    /// Gets an upcoming stream ready to open (its direct audio stream, or its page resolved) on
    /// background capacity. Completes when it is ready or could not be; never throws.
    /// </summary>
    Task PreparePlaybackAsync(string url);
    void Register(string path, RemoteTrackInfo info);
}

internal sealed class StreamingService : IStreamingService
{
    internal static StreamingService Instance { get; } = new();

    // The song behind each track queued for a service's own player, so it can be played elsewhere when the service
    // cannot play it.
    private readonly ConcurrentDictionary<string, MusicTrack> serviceTracks = new(StringComparer.Ordinal);

    private sealed record Album(MusicCollection Songs);

    private readonly SessionLookupCache<Album> albums = new(capacity: 64);

    private StreamingService()
    {
    }

    public bool IsYouTubeResolverAvailable => YtDlp.IsInstalled();

    public bool IsCollectionLink(string url) =>
        AppleMusicLinkParser.IsAppleMusicUrl(url) || SpotifyLinkParser.IsSpotifyUrl(url);

    // An album's songs do not change, unlike a playlist's, so they are read once a session. What a service gives
    // depends on who is signed in, so that is part of the key.
    public async Task<MusicCollection> ResolveCollectionAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!IsAlbumLink(url)) return await ReadCollectionAsync(url, cancellationToken).ConfigureAwait(false);
        var key = $"{await Task.Run(() => StreamingSessionStore.SignedInProvider, cancellationToken).ConfigureAwait(false)}\n{url}";
        var album = await albums.GetOrAddAsync(key, async () => new Album(await ReadCollectionAsync(url, CancellationToken.None).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
        if (album!.Songs.Error is not null) albums.Remove(key);
        return album.Songs;
    }

    private static bool IsAlbumLink(string url) =>
        AppleMusicLink.TryParse(url, out var apple) ? apple.Kind == AppleMusicLinkKind.Album
        : SpotifyLinkParser.TryParseUrl(url, out var spotify) && spotify.Kind == SpotifyLinkKind.Album;

    private static async Task<MusicCollection> ReadCollectionAsync(string url, CancellationToken cancellationToken)
    {
        if (AppleMusicLinkParser.IsAppleMusicUrl(url))
        {
            var resolution = await AppleMusicResolver.ResolveAsync(url, cancellationToken).ConfigureAwait(false);
            return resolution.Error is null
                ? MusicCollection.Success(resolution.Tracks)
                : MusicCollection.Failure(resolution.Error);
        }
        if (SpotifyLinkParser.IsSpotifyUrl(url))
            return await SpotifyResolver.ResolveAsync(url, cancellationToken).ConfigureAwait(false);
        return MusicCollection.Failure("This link is not a supported music service link.");
    }

    // A song in the library plays from there.
    // A music video is found somewhere it plays as video (MusicVideoResolver): no service's song player shows one.
    // A Spotify track plays in full in Spotify's own player for a signed-in listener, unless Spotify has said it cannot
    // here. A signed-in Apple Music subscriber hears Apple Music songs in full from Apple Music itself. Anything else
    // is matched to a full YouTube Music upload, falling back to the service's preview clip.
    public Task<string?> ResolvePlayableUrlAsync(MusicTrack track, CancellationToken cancellationToken = default)
    {
        if (track.LibraryPath is { } own) return Task.FromResult<string?>(own);
        if (track.IsVideo) return MusicVideoResolver.ResolveAsync(track, cancellationToken);
        if (track.SpotifyId is { } spotifyId && SpotifyTrackUri.IsTrackId(spotifyId) &&
            SpotifyPlaybackAvailability.CanPlay && StreamingSessionStore.HasSignedIn(StreamingProvider.Spotify))
        {
            var path = SpotifyTrackUri.Create(spotifyId);
            serviceTracks[path] = track;
            return Task.FromResult<string?>(path);
        }
        return ResolveOutsideSpotifyAsync(track, cancellationToken);
    }

    public Task<string?> ResolveFallbackUrlAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!serviceTracks.TryGetValue(path, out var track))
        {
            // A queue put back from an earlier session knows only what its songs are called.
            if (!TryGet(path, out var info) || string.IsNullOrWhiteSpace(info.Title)) return Task.FromResult<string?>(null);
            track = new MusicTrack(info.Title, info.Artist, info.Album, info.ArtworkUrl, null, TimeSpan.Zero);
        }
        return MediaSource.IsAppleMusic(path)
            ? ResolveOutsideServicesAsync(track, cancellationToken)
            : ResolveOutsideSpotifyAsync(track, cancellationToken);
    }

    private async Task<string?> ResolveOutsideSpotifyAsync(MusicTrack track, CancellationToken cancellationToken)
    {
        if (track.AppleMusicId is { } appleMusicId && StreamingSessionStore.IsSignedIn(StreamingProvider.AppleMusic))
        {
            var path = AppleMusicTrackUri.Create(appleMusicId);
            serviceTracks[path] = track;
            return path;
        }
        return await ResolveOutsideServicesAsync(track, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> ResolveOutsideServicesAsync(MusicTrack track, CancellationToken cancellationToken)
    {
        var watchUrl = await YtDlp.ResolveTrackAsync(track, cancellationToken).ConfigureAwait(false);
        if (watchUrl is not null) return watchUrl;
        return string.IsNullOrWhiteSpace(track.PreviewUrl) ? null : track.PreviewUrl;
    }

    // Apple Music and Spotify playlists carry details; any other link gives null.
    public Task<StreamingPlaylistDetails?> GetPlaylistDetailsAsync(string url, CancellationToken cancellationToken = default) =>
        SpotifyLinkParser.IsSpotifyUrl(url)
            ? SpotifyResolver.GetPlaylistDetailsAsync(url, cancellationToken)
            : AppleMusicResolver.GetPlaylistDetailsAsync(url, cancellationToken);

    public Task<RemoteTrackInfo?> GetMetadataAsync(string url, CancellationToken cancellationToken = default) =>
        StreamMetadata.ResolveAsync(url, cancellationToken);

    public Task<byte[]?> GetArtworkAsync(string path, CancellationToken cancellationToken = default) =>
        RemoteTrackRegistry.GetArtworkAsync(path, cancellationToken);

    public Task<StreamResolver.ResolvedStream> ResolveDirectStreamAsync(string url, CancellationToken cancellationToken = default) =>
        StreamResolver.ResolveAsync(url, cancellationToken);

    public DirectStream? CachedDirectAudio(string watchUrl) => YtDlp.CachedDirectAudio(watchUrl);

    public Task<DirectStream?> ResolveDirectAudioAsync(string watchUrl, CancellationToken cancellationToken = default) =>
        YtDlp.ResolveDirectAudioAsync(watchUrl, urgent: true, cancellationToken);

    public void ForgetDirectAudio(string watchUrl) => YtDlp.ForgetDirectAudio(watchUrl);

    public async Task PreparePlaybackAsync(string url)
    {
        if (!MediaSource.IsStream(url)) return;
        try
        {
            if (MediaSource.IsYouTubeMusic(url)) await YtDlp.ResolveDirectAudioAsync(url, urgent: false).ConfigureAwait(false);
            else await StreamResolver.ResolveAsync(url).ConfigureAwait(false);
        }
        catch (Exception ex) { AppLog.Append("streaming.log", $"Preparing {url} failed: {ex.Message}"); }
    }

    public void Register(string path, RemoteTrackInfo info) => RemoteTrackRegistry.Register(path, info);

    public bool TryGet(string path, out RemoteTrackInfo info) => RemoteTrackRegistry.TryGet(path, out info);

    public byte[]? GetCachedArtwork(string path) => RemoteTrackRegistry.GetCachedArtwork(path);
}
