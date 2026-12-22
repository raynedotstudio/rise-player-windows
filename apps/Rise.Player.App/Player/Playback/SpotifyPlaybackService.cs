using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Plays Spotify tracks (<c>spotify:track:{id}</c>) in full, for a signed-in Premium listener, through Spotify's own
/// web player running out of sight. Tracks start on that page's own player only; the listener's other Spotify apps
/// and devices are never controlled. Spotify's audio is DRM-protected inside the browser and out of reach of the app,
/// so effects that need the audio (equaliser, visualisers) are mpv-only.
/// When full tracks cannot play here (no Premium, or no protected-audio support), opening one throws
/// <see cref="StreamingPlaybackUnavailableException"/> so the caller can play the song from another source.
/// </summary>
internal sealed class SpotifyPlaybackService : IStreamingPlayback, IPlaybackWarmUp, IPlaybackCompletionSource
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    // Warm-up waits for the app to finish starting, so the hidden player never slows the first window.
    private static readonly TimeSpan WarmUpDelay = TimeSpan.FromSeconds(4);

    // The player's browser takes a few hundred megabytes, so it is closed once nothing has used it for a while. The
    // queue may soon come back to this service, and starting again takes a few seconds, so that is not done at once.
    private static readonly TimeSpan ReleaseDelay = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan RenewalMargin = TimeSpan.FromMinutes(2);

    private readonly ISpotifyWebPlayer player;
    private readonly IdleRelease idle;
    // Held from opening an item until it is stopped.
    private IDisposable? mediaUse;
    // Starts the page again shortly before the saved sign-in runs out, because only the page can renew it.
    private readonly Timer renewal;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<SpotifyBridgeMessage>> pendingLoads = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private TaskCompletionSource<bool> ready = NewReadySource();
    private int volume = 100;
    private bool muted;
    // The clock only runs once Spotify reports the track playing, so the position never runs ahead of what is heard.
    private bool isPlaying;
    private bool clockRunning;
    private long positionMs;
    private long durationMs;
    private long positionTimestamp;
    private bool hasMedia;
    private bool completionArmed;
    private bool disposed;

    public event EventHandler<string>? Failed;
    public event EventHandler? Completed;

    internal SpotifyPlaybackService(ISpotifyWebPlayer player)
    {
        this.player = player;
        player.MessageReceived += OnMessageReceived;
        idle = new IdleRelease(ReleaseDelay, () => _ = ReleaseAsync());
        renewal = new Timer(_ => WarmUp());
        StreamingSessionStore.SessionChanged += OnSessionChanged;
    }

    public bool Plays(string path) => MediaSource.IsSpotify(path);

    /// <summary>
    /// Starts Spotify's player in the background when the user has signed in, so the first track starts quickly. The
    /// page also renews the saved sign-in, which otherwise lasts an hour.
    /// </summary>
    public void WarmUp()
    {
        if (StreamingSessionStore.HasSignedIn(StreamingProvider.Spotify))
            _ = WarmUpAsync(reload: false);
    }

    private async Task WarmUpAsync(bool reload)
    {
        try
        {
            await Task.Delay(WarmUpDelay);
            if (disposed) return;
            using var use = idle.Use();
            await player.StartAsync(reload);
            // The page has renewed the sign-in by the time it is ready.
            await WaitForReadyAsync();
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // Warming is best-effort; the first open starts the player itself.
            Log($"Warming the Spotify player failed: {ex.Message}");
        }
    }

    // A new sign-in reaches the page only after a reload, which is done now rather than on the next track.
    private void OnSessionChanged(object? sender, StreamingProvider provider)
    {
        if (provider != StreamingProvider.Spotify || disposed || !StreamingSessionStore.IsSignedIn(provider)) return;
        lock (gate)
            if (ready.Task.IsCompleted) ready = NewReadySource();
        // Another account may have Premium.
        SpotifyPlaybackAvailability.UnavailableReason = null;
        _ = WarmUpAsync(reload: true);
    }

    private void SetMediaUse(IDisposable? use) => Interlocked.Exchange(ref mediaUse, use)?.Dispose();

    // The next open starts the player again and waits for the new page to say it is ready.
    private async Task ReleaseAsync()
    {
        await RunAsync(player.ReleaseAsync(() => idle.TryRelease(() =>
        {
            lock (gate) ready = NewReadySource();
        })));
        if (disposed || StreamingSessionStore.Load(StreamingProvider.Spotify)?.ExpiresAt is not { } expiresAt) return;
        var wait = expiresAt - DateTimeOffset.UtcNow - RenewalMargin;
        renewal.Change(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    public bool CanSetVolume => true;

    public int Volume
    {
        get => volume;
        set
        {
            volume = Math.Max(0, value);
            _ = RunAsync(player.SetVolumeAsync(Gain));
        }
    }

    public bool IsMuted
    {
        get => muted;
        set
        {
            muted = value;
            _ = RunAsync(player.SetVolumeAsync(Gain));
        }
    }

    // The same cubic curve as mpv, so one slider position is one loudness for every engine. Spotify's player cannot go
    // above full volume, so a boost past 100% plays at full volume.
    private double Gain => muted ? 0 : Math.Pow(Math.Min(volume, 100) / 100.0, 3);

    public async Task<MediaProperties> OpenAsync(string path)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!SpotifyTrackUri.TryGetTrackId(path, out var trackId))
            throw new NotSupportedException("This is not a Spotify track.");
        ThrowIfUnavailable();

        SetMediaUse(idle.Use());
        Log($"Opening Spotify track {trackId}.");
        await EnsureReadyAsync();

        var requestId = Guid.NewGuid().ToString("N");
        var load = new TaskCompletionSource<SpotifyBridgeMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingLoads[requestId] = load;
        lock (gate)
        {
            hasMedia = false;
            completionArmed = false;
            isPlaying = false;
            SetClock(0, running: false);
            durationMs = 0;
        }
        try
        {
            await player.SetVolumeAsync(Gain);
            await player.LoadAsync(requestId, trackId);
            var loaded = await load.Task.WaitAsync(LoadTimeout);
            if (loaded.Kind == SpotifyBridgeMessageKind.LoadFailed)
            {
                // Whatever stopped this track (a busy service, a song not offered here), another source can play it.
                Log($"Spotify could not start track {trackId}: {loaded.Message}");
                ThrowIfUnavailable();
                throw new StreamingPlaybackUnavailableException($"Spotify couldn't play this song: {loaded.Message}");
            }
            Log($"Spotify started track {trackId} ({loaded.DurationMs / 1000} s) in {loaded.StartMs} ms.");

            lock (gate)
            {
                hasMedia = true;
                completionArmed = true;
                // Spotify starts the track itself; reporting it as playing stops the caller from toggling it back.
                isPlaying = true;
                SetClock(0, running: false);
                durationMs = loaded.DurationMs;
            }
            return new MediaProperties(path, loaded.Title, loaded.Artist, loaded.Album, 0, "Spotify") { IsStream = true };
        }
        catch (TimeoutException)
        {
            throw new StreamingPlaybackUnavailableException("Spotify took too long to start this song.");
        }
        finally
        {
            pendingLoads.TryRemove(requestId, out _);
        }
    }

    public Task TogglePauseAsync()
    {
        bool play;
        lock (gate)
        {
            if (!hasMedia) return Task.CompletedTask;
            play = !isPlaying;
            isPlaying = play;
            // Pausing freezes the clock now; resuming waits for Spotify to report that audio has restarted.
            SetClock(CurrentPositionUnsafe(), running: false);
        }
        return play ? player.PlayAsync() : player.PauseAsync();
    }

    public Task StopAsync()
    {
        lock (gate)
        {
            hasMedia = false;
            completionArmed = false;
            isPlaying = false;
            SetClock(0, running: false);
        }
        SetMediaUse(null);
        return player.StopAsync();
    }

    public void Seek(long milliseconds)
    {
        lock (gate)
        {
            if (!hasMedia) return;
            SetClock(Math.Clamp(milliseconds, 0, Math.Max(0, durationMs)), clockRunning);
        }
        _ = RunAsync(player.SeekAsync(TimeSpan.FromMilliseconds(milliseconds)));
    }

    public PlaybackState GetState()
    {
        lock (gate)
            return new PlaybackState(isPlaying, hasMedia && durationMs > 0, CurrentPositionUnsafe(), durationMs);
    }

    private void ThrowIfUnavailable()
    {
        if (SpotifyPlaybackAvailability.UnavailableReason is { } reason) throw new StreamingPlaybackUnavailableException(reason);
    }

    // The first open starts the hidden player; a page that has not signed in is reloaded once, because the user may
    // have signed in through the sign-in dialog after the page loaded.
    private async Task EnsureReadyAsync()
    {
        await player.StartAsync(reload: false);
        if (await WaitForReadyAsync()) return;
        ThrowIfUnavailable();

        lock (gate) ready = NewReadySource();
        await player.StartAsync(reload: true);
        if (await WaitForReadyAsync()) return;
        ThrowIfUnavailable();
        throw new InvalidOperationException(
            "Spotify needs you to sign in again before it can play full songs. Open Settings > Streaming services and sign in to Spotify.");
    }

    // True once the page is signed in with a player; false when it says full tracks cannot play here.
    private async Task<bool> WaitForReadyAsync()
    {
        Task<bool> task;
        lock (gate) task = ready.Task;
        try
        {
            return await task.WaitAsync(StartTimeout);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("Spotify did not start. Check your connection and try again.");
        }
    }

    private void OnMessageReceived(object? sender, SpotifyBridgeMessage message)
    {
        switch (message.Kind)
        {
            case SpotifyBridgeMessageKind.Ready:
                lock (gate)
                {
                    if (ready.Task.IsCompleted) ready = NewReadySource();
                    ready.TrySetResult(true);
                }
                Log("Spotify player ready.");
                break;
            case SpotifyBridgeMessageKind.Unavailable:
                SpotifyPlaybackAvailability.UnavailableReason = message.Message;
                lock (gate) ready.TrySetResult(false);
                Log($"Spotify can't play full tracks here: {message.Message}");
                // Spotify in Rise is for Premium accounts only; one signed in before that was checked is signed out.
                if (message.PremiumRequired) StreamingSessionStore.Clear(StreamingProvider.Spotify);
                break;
            case SpotifyBridgeMessageKind.Token:
                OnToken(message);
                break;
            case SpotifyBridgeMessageKind.Loaded:
            case SpotifyBridgeMessageKind.LoadFailed:
                if (pendingLoads.TryGetValue(message.RequestId, out var load)) load.TrySetResult(message);
                break;
            case SpotifyBridgeMessageKind.State:
                OnState(message);
                break;
            case SpotifyBridgeMessageKind.Ended:
                OnEnded();
                break;
            case SpotifyBridgeMessageKind.Error:
                Log($"Spotify player error: {message.Message}");
                bool playing;
                lock (gate)
                {
                    playing = hasMedia;
                    if (playing)
                    {
                        hasMedia = false;
                        completionArmed = false;
                        isPlaying = false;
                        SetClock(CurrentPositionUnsafe(), running: false);
                    }
                }
                if (playing && pendingLoads.IsEmpty) Failed?.Invoke(this, $"Spotify stopped playing: {message.Message}");
                break;
        }
    }

    // The page renews its own token; saving it keeps the app's other Spotify requests (home, library) signed in.
    private static void OnToken(SpotifyBridgeMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.AccessToken)) return;
        // Spotify's private endpoints need the client token too; a token without one waits for the next renewal.
        var clientToken = string.IsNullOrWhiteSpace(message.ClientToken)
            ? StreamingSessionStore.Load(StreamingProvider.Spotify)?.SecondaryToken
            : message.ClientToken;
        if (string.IsNullOrWhiteSpace(clientToken)) return;
        DateTimeOffset? expiresAt = message.ExpiresAtMs > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(message.ExpiresAtMs)
            : DateTimeOffset.UtcNow.AddMinutes(50);
        StreamingSessionStore.Refresh(new StreamingSession(StreamingProvider.Spotify, message.AccessToken,
            SecondaryToken: clientToken, ExpiresAt: expiresAt));
    }

    private void OnState(SpotifyBridgeMessage message)
    {
        lock (gate)
        {
            if (!hasMedia) return;
            // Spotify's reported position lags slightly behind the audio; a report a little behind the clock is kept
            // from stepping the position back.
            var position = AppleMusicPlaybackRules.ReconcilePosition(
                CurrentPositionUnsafe(), message.PositionMs, clockRunning, message.IsPlaying);
            isPlaying = message.IsPlaying;
            SetClock(position, running: message.IsPlaying);
            if (message.DurationMs > 0) durationMs = message.DurationMs;
        }
    }

    private void OnEnded()
    {
        lock (gate)
        {
            if (!completionArmed) return;
            completionArmed = false;
            hasMedia = false;
            isPlaying = false;
            SetClock(durationMs, running: false);
        }
        Completed?.Invoke(this, EventArgs.Empty);
    }

    private void SetClock(long position, bool running)
    {
        positionMs = position;
        clockRunning = running;
        positionTimestamp = Stopwatch.GetTimestamp();
    }

    private long CurrentPositionUnsafe()
    {
        if (!clockRunning) return positionMs;
        var advanced = positionMs + (long)Stopwatch.GetElapsedTime(positionTimestamp).TotalMilliseconds;
        return durationMs > 0 ? Math.Min(advanced, durationMs) : advanced;
    }

    private static async Task RunAsync(Task command)
    {
        try { await command; }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            Debug.WriteLine(ex);
        }
    }

    private static void Log(string message) => AppLog.Append("streaming.log", message);

    private static TaskCompletionSource<bool> NewReadySource() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        idle.Dispose();
        renewal.Dispose();
        player.MessageReceived -= OnMessageReceived;
        StreamingSessionStore.SessionChanged -= OnSessionChanged;
        foreach (var load in pendingLoads.Values) load.TrySetCanceled();
        player.Dispose();
    }
}

/// <summary>
/// Whether full Spotify tracks can play in Spotify's own player on this PC, as that player last said. Songs are queued
/// for it only while they can; otherwise they are matched elsewhere.
/// </summary>
internal static class SpotifyPlaybackAvailability
{
    private static volatile string? unavailableReason;

    /// <summary>Why full tracks cannot play here; null while they can, or before the player has started.</summary>
    internal static string? UnavailableReason
    {
        get => unavailableReason;
        set => unavailableReason = value;
    }

    internal static bool CanPlay => unavailableReason is null;
}
