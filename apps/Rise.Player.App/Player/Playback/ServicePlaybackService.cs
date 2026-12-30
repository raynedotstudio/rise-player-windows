using System;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// Plays a streaming service's songs in full, for a signed-in listener, through the service's own web player running
/// out of sight. The shared core has the player and what it runs in (see <see cref="ServicePlayer"/>); this has the words
/// for what goes wrong. The sound never passes through the app, so the equaliser cannot work with it. Visualisers can, as
/// they listen to what the computer plays.
/// </summary>
internal abstract class ServicePlaybackService :
    IStreamingPlayback, IPlaybackWarmUp, IPlaybackCompletionSource, ICrossfadePlayback, INextItemPlayback, ISmartVolumePlayback
{
    private readonly string service;
    private int volume = 100;
    private bool isMuted;
    private int crossfadeSeconds;
    private bool smartVolume;
    private bool disposed;

    protected ServicePlaybackService(StreamingProvider provider)
    {
        service = StreamingProviderNames.Of(provider);
        Player = StreamingShell.Client.OpenPlayer(provider);
        Player.Completed += (_, _) => Completed?.Invoke(this, EventArgs.Empty);
        Player.Stopped += (_, stop) => Failed?.Invoke(this, stop.IsPreview
            ? $"{service} only offered a short preview. Check that your {service} subscription is active, then sign in again in Settings > Streaming services."
            : $"{service} stopped playing: {stop.Detail}");
    }

    protected ServicePlayer Player { get; }

    public event EventHandler<string>? Failed;
    public event EventHandler? Completed;

    public abstract PlaybackEngine Engine { get; }

    /// <summary>Has Windows get ready for the first song, without opening a player.</summary>
    public void Ready() => _ = Task.Run(Player.Ready);

    // Reading the sign-in can mean decrypting it.
    public void WarmUp() => _ = Task.Run(Player.WarmUp);

    public async Task<MediaProperties> OpenAsync(string path)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var opened = await Player.OpenAsync(path);
        return opened.Problem is { } problem
            ? throw FailureOf(problem, opened)
            : new MediaProperties(path, opened.Title, opened.Artist, opened.Album, 0, service) { IsStream = true };
    }

    // A song that is StreamingPlaybackUnavailableException is played from another source instead.
    private Exception FailureOf(ServicePlayerProblem problem, ServicePlayerOpened opened)
    {
        var words = Describe(problem, opened.Detail);
        if (opened.PlaysElsewhere) return new StreamingPlaybackUnavailableException(words);
        return problem switch
        {
            ServicePlayerProblem.NotSupported => new NotSupportedException(words),
            ServicePlayerProblem.NotStarted or ServicePlayerProblem.TooSlow => new TimeoutException(words),
            _ => new InvalidOperationException(words),
        };
    }

    private string Describe(ServicePlayerProblem problem, string detail) => problem switch
    {
        ServicePlayerProblem.NotSupported => $"This is not a song {service} can play.",
        ServicePlayerProblem.NotStarted => $"{service} did not start. Check your connection and try again.",
        ServicePlayerProblem.SignIn =>
            $"{service} needs you to sign in again before it can play full songs. Open Settings > Streaming services and sign in to {service}.",
        ServicePlayerProblem.TooSlow => TooSlow(detail),
        ServicePlayerProblem.StationFailed => $"{service} could not play this station: {detail}",
        ServicePlayerProblem.SongFailed => $"{service} couldn't play this song{SongDetail(detail)}",
        ServicePlayerProblem.Unavailable => detail,
        _ => $"The {service} player could not be opened: {detail}",
    };

    protected virtual string TooSlow(string kind) => $"{service} took too long to start this {kind}. Check your connection and try again.";

    // Apple's reasons are error codes, which tell a listener nothing. They are in the log.
    protected virtual string SongDetail(string detail) => ".";

    public Task TogglePauseAsync() => Do(Player.Toggle);

    public Task StopAsync() => Do(Player.Stop);

    public void Seek(long milliseconds) => Player.Seek(milliseconds);

    public bool CanSetVolume => true;

    public int Volume
    {
        get => volume;
        set => Player.SetVolume(volume = Math.Max(0, value), isMuted);
    }

    public bool IsMuted
    {
        get => isMuted;
        set => Player.SetVolume(volume, isMuted = value);
    }

    public void PrepareNext(string path) => Player.Prepare(path);

    /// <summary>Songs fade out and the next one fades in, but they do not overlap as local files do: there is one player.</summary>
    public int CrossfadeSeconds
    {
        get => crossfadeSeconds;
        set => Player.SetCrossfade(crossfadeSeconds = value);
    }

    /// <summary>
    /// Only turns loud songs down, by an estimate from the service's preview of each song: the player's volume cannot go
    /// above 1.
    /// </summary>
    public bool SmartVolume
    {
        get => smartVolume;
        set => Player.SetSmartVolume(smartVolume = value);
    }

    public PlaybackState GetState()
    {
        var state = Player.State;
        return new PlaybackState(state.IsPlaying, state.HasMedia && state.DurationMs > 0, state.PositionMs, state.DurationMs);
    }

    protected static Task Do(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Player.Dispose();
    }
}

/// <summary>
/// Apple Music songs (<c>applemusic://song/{id}</c>) and radio stations (<c>applemusic://station/{id}</c>). A station is
/// one queue item that reports each song it moves on to.
/// </summary>
internal sealed class AppleMusicPlaybackService : ServicePlaybackService, IContinuousPlayback, ISpeedPlayback
{
    internal AppleMusicPlaybackService() : base(StreamingProvider.AppleMusic) =>
        Player.StationSongChanged += (_, song) => NowPlayingChanged?.Invoke(this, ChangeTo(song));

    public event EventHandler<NowPlayingChange>? NowPlayingChanged;

    public override PlaybackEngine Engine => PlaybackEngine.AppleMusic;

    public void SetSpeed(double speed, bool keepsPitch) => Player.SetSpeed(speed, keepsPitch);

    public bool CanSkip => Player.State is { HasMedia: true, IsStation: true };

    public NowPlayingChange? NowPlaying => Player.StationSong is { } song ? ChangeTo(song) : null;

    public Task SkipAsync() => Do(Player.Skip);

    private static NowPlayingChange ChangeTo(StationSong song) => new(song.Path, song.Title, song.Artist, song.Album, song.ArtworkUrl);
}

/// <summary>
/// Spotify tracks (<c>spotify:track:{id}</c>), for a Premium listener. While another of the listener's devices plays, that
/// one is shown and controlled.
/// </summary>
internal sealed class SpotifyPlaybackService : ServicePlaybackService, IContinuousPlayback
{
    internal SpotifyPlaybackService() : base(StreamingProvider.Spotify) =>
        Player.StationSongChanged += (_, song) => NowPlayingChanged?.Invoke(this, new(song.Path, song.Title, song.Artist, song.Album, song.ArtworkUrl));

    /// <summary>Raised when Spotify plays another release of the song than the one asked for, which is then what is shown.</summary>
    public event EventHandler<NowPlayingChange>? NowPlayingChanged;

    public NowPlayingChange? NowPlaying => null;

    /// <summary>What another of Spotify's apps put on goes on there, as this queue only has the song that plays.</summary>
    public bool CanSkip => Player.FollowsOtherApp;

    public Task SkipAsync() => Do(Player.Skip);

    public override PlaybackEngine Engine => PlaybackEngine.Spotify;

    protected override string SongDetail(string detail) => $": {detail}";

    protected override string TooSlow(string kind) => "Spotify took too long to start this song.";
}
