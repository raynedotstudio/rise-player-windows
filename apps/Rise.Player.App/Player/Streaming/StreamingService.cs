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
    /// <summary>What the song at a path is called, or null when nobody said.</summary>
    RemoteTrackInfo? Find(string path);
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
    Task<OpenedStream> ResolveDirectStreamAsync(string url, CancellationToken cancellationToken = default);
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

    public bool IsYouTubeResolverAvailable => StreamingShell.Client.YtDlp.IsInstalled;

    public bool IsCollectionLink(string url) =>
        AppleMusicLinkParser.IsAppleMusicUrl(url) || SpotifyLinkParser.IsSpotifyUrl(url);

    public async Task<MusicCollection> ResolveCollectionAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!IsCollectionLink(url)) return MusicCollection.Failure("This link is not a supported music service link.");
        var found = await StreamingShell.Client.CollectionAsync(url, cancellationToken).ConfigureAwait(false);
        return found.Problem is { } problem
            ? MusicCollection.Failure(AppleMusicLinkParser.IsAppleMusicUrl(url) ? AppleMusicText(problem) : SpotifyText(problem))
            : MusicCollection.Success(found.Tracks);
    }

    private static string AppleMusicText(StreamingProblem problem) => problem switch
    {
        StreamingProblem.NotSupported => Strings.Get("Vm_AppleMusic_LinkNotSupported.Text"),
        StreamingProblem.SignIn => "Sign in to Apple Music in Settings > Streaming services to open playlists, mixes and library items.",
        StreamingProblem.SignInForStation => "Sign in to Apple Music in Settings > Streaming services to play radio stations.",
        StreamingProblem.SignInForVideo => Strings.Get("Vm_MusicVideo_SignIn.Text"),
        StreamingProblem.SessionExpired => Strings.Get("Vm_AppleMusic_SessionExpired.Text"),
        StreamingProblem.StationUnavailable => "Apple Music couldn't open this station.",
        StreamingProblem.VideoNotFound => Strings.Get("Vm_MusicVideo_NotFound.Text"),
        _ => "Apple Music returned no playable tracks for this link.",
    };

    private static string SpotifyText(StreamingProblem problem) => problem == StreamingProblem.NotSupported
        ? "This is not a recognised Spotify track, album, artist or playlist link."
        : "Spotify returned no readable tracks for this link.";

    public Task<string?> ResolvePlayableUrlAsync(MusicTrack track, CancellationToken cancellationToken = default) =>
        StreamingShell.Client.PlayableAsync(track, cancellationToken);

    public Task<string?> ResolveFallbackUrlAsync(string path, CancellationToken cancellationToken = default) =>
        StreamingShell.Client.FallbackAsync(path, cancellationToken);

    // Apple Music and Spotify playlists carry details; any other link gives null.
    public Task<StreamingPlaylistDetails?> GetPlaylistDetailsAsync(string url, CancellationToken cancellationToken = default) =>
        StreamingShell.Client.PlaylistDetailsAsync(url, cancellationToken);

    public Task<RemoteTrackInfo?> GetMetadataAsync(string url, CancellationToken cancellationToken = default) =>
        MediaSource.IsYouTube(url) ? StreamingShell.Client.StreamInfoAsync(url, cancellationToken) : Task.FromResult<RemoteTrackInfo?>(null);

    public Task<byte[]?> GetArtworkAsync(string path, CancellationToken cancellationToken = default) =>
        StreamingShell.Client.TrackArtworkAsync(path, cancellationToken);

    public Task<OpenedStream> ResolveDirectStreamAsync(string url, CancellationToken cancellationToken = default) =>
        StreamingShell.Client.OpenStreamAsync(url, cancellationToken);

    /// <summary>What to tell the user about a stream that cannot be opened.</summary>
    internal static string Describe(StreamFailure failure, string url) => failure.Kind switch
    {
        StreamFailureKind.Refused => $"The stream URL returned HTTP {failure.Status}. The stream may be unavailable or expired.",
        StreamFailureKind.Protected => "This stream is protected with Widevine, PlayReady, or FairPlay DRM. Encrypted DRM streams cannot be decrypted without a licensed CDM.",
        StreamFailureKind.ProtectedSmoothStreaming => "This Smooth Streaming manifest uses DRM encryption, which libmpv cannot decrypt.",
        _ => $"Unable to reach '{new Uri(url).Host}'.",
    };

    public DirectStream? CachedDirectAudio(string watchUrl) => StreamingShell.Client.ReadyStream(watchUrl);

    public Task<DirectStream?> ResolveDirectAudioAsync(string watchUrl, CancellationToken cancellationToken = default) =>
        StreamingShell.Client.DirectStreamAsync(watchUrl, isUrgent: true, cancellationToken);

    public void ForgetDirectAudio(string watchUrl) => StreamingShell.Client.ForgetStream(watchUrl);

    public async Task PreparePlaybackAsync(string url)
    {
        if (!MediaSource.IsStream(url)) return;
        try
        {
            if (MediaSource.IsYouTubeMusic(url)) await StreamingShell.Client.DirectStreamAsync(url, isUrgent: false).ConfigureAwait(false);
            else await StreamingShell.Client.OpenStreamAsync(url).ConfigureAwait(false);
        }
        catch (Exception ex) { AppLog.Append("streaming.log", $"Preparing {url} failed: {ex.Message}"); }
    }

    public void Register(string path, RemoteTrackInfo info) => StreamingShell.Client.SetTrackDetails(path, info);

    public RemoteTrackInfo? Find(string path) => StreamingShell.Client.TrackDetails(path);

    public byte[]? GetCachedArtwork(string path) => StreamingShell.Client.ReadyArtwork(path);
}
