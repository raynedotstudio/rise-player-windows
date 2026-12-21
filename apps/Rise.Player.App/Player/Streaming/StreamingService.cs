using System;
using Rise.App.Player.Services;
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

    private StreamingService()
    {
    }

    public bool IsYouTubeResolverAvailable => YtDlp.IsInstalled();

    public bool IsCollectionLink(string url) =>
        AppleMusicLinkParser.IsAppleMusicUrl(url) || SpotifyLinkParser.IsSpotifyUrl(url);

    public async Task<MusicCollection> ResolveCollectionAsync(string url, CancellationToken cancellationToken = default)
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

    // A signed-in Apple Music subscriber hears Apple Music songs in full from Apple Music itself. Anything else is
    // matched to a full YouTube Music upload, falling back to the service's preview clip.
    public async Task<string?> ResolvePlayableUrlAsync(MusicTrack track, CancellationToken cancellationToken = default)
    {
        if (track.AppleMusicId is { } appleMusicId && StreamingSessionStore.IsSignedIn(StreamingProvider.AppleMusic))
            return AppleMusicTrackUri.Create(appleMusicId);
        var watchUrl = await YtDlp.ResolveTrackAsync(track, cancellationToken).ConfigureAwait(false);
        if (watchUrl is not null) return watchUrl;
        return string.IsNullOrWhiteSpace(track.PreviewUrl) ? null : track.PreviewUrl;
    }

    // Only Apple Music playlists carry details today; any other link gives null.
    public Task<StreamingPlaylistDetails?> GetPlaylistDetailsAsync(string url, CancellationToken cancellationToken = default) =>
        AppleMusicResolver.GetPlaylistDetailsAsync(url, cancellationToken);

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
