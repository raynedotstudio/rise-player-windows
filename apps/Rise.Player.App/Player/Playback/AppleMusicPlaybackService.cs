using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>
/// Plays Apple Music songs (<c>applemusic://song/{id}</c>) in full, and radio stations
/// (<c>applemusic://station/{id}</c>), for a signed-in subscriber, through Apple's own web player. A station is one
/// queue item that reports each song it moves on to. Position is reported by the player a few times a second and advanced locally in between, so the
/// seek bar moves smoothly. Apple's audio is DRM-protected inside the browser, out of reach of the app (Windows also
/// silences it in loopback capture), so effects that need the audio (equaliser, visualisers) are mpv-only.
/// </summary>
internal sealed class AppleMusicPlaybackService : IStreamingPlayback, IPlaybackWarmUp, IPlaybackCompletionSource, IContinuousPlayback, ICrossfadePlayback
{
    public bool Plays(string path) => MediaSource.IsAppleMusic(path);

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan CatalogLookupTimeout = TimeSpan.FromSeconds(10);

    // Warm-up waits for the app to finish starting, so the hidden player never slows the first window.
    private static readonly TimeSpan WarmUpDelay = TimeSpan.FromSeconds(3);

    // The player's browser takes a few hundred megabytes, so it is closed once nothing has used it for a while. The
    // queue may soon come back to this service, and starting again takes a few seconds, so that is not done at once.
    private static readonly TimeSpan ReleaseDelay = TimeSpan.FromMinutes(3);

    private readonly IAppleMusicWebPlayer player;
    private readonly IdleRelease idle;
    // Held from opening an item until it is stopped.
    private IDisposable? mediaUse;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<AppleMusicBridgeMessage>> pendingLoads = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private TaskCompletionSource<bool> ready = NewReadySource();
    private int volume = 100;
    private bool muted;
    // What the transport shows. The clock below only runs once Apple's player confirms the audio is playing, so the
    // position (and synced lyrics) never runs ahead of what is heard while a song buffers.
    private bool isPlaying;
    private bool clockRunning;
    private long positionMs;
    private long durationMs;
    private long catalogDurationMs;
    private long positionTimestamp;
    private bool hasMedia;
    // The open station's queue path, or null when a song is open.
    private string? stationPath;
    // The song that station is on.
    private NowPlayingChange? stationSong;
    private bool completionArmed;
    private bool previewChecked;
    private bool disposed;

    public event EventHandler<string>? Failed;
    public event EventHandler? Completed;
    public event EventHandler<NowPlayingChange>? NowPlayingChanged;

    public bool CanSkip
    {
        get { lock (gate) return hasMedia && stationPath is not null; }
    }

    public NowPlayingChange? NowPlaying
    {
        get { lock (gate) return hasMedia && stationPath is not null ? stationSong : null; }
    }

    internal AppleMusicPlaybackService(IAppleMusicWebPlayer player)
    {
        this.player = player;
        player.MessageReceived += OnMessageReceived;
        idle = new IdleRelease(ReleaseDelay, () => _ = ReleaseAsync());
        StreamingSessionStore.SessionChanged += OnSessionChanged;
    }

    /// <summary>
    /// Loads Apple's player and starts the browser's DRM module in the background when the user is signed in, so the
    /// first song starts as quickly as the rest.
    /// </summary>
    public void WarmUp()
    {
        if (StreamingSessionStore.IsSignedIn(StreamingProvider.AppleMusic))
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
            await EnsureAuthorizedAsync();
            await player.WarmUpAsync();
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // Warming is best-effort; the first open starts the player itself.
            Log($"Warming the Apple Music player failed: {ex.Message}");
        }
    }

    // A new sign-in reaches the page only after a reload, which is done now rather than on the next song.
    private void OnSessionChanged(object? sender, StreamingProvider provider)
    {
        if (provider != StreamingProvider.AppleMusic || disposed || !StreamingSessionStore.IsSignedIn(provider)) return;
        lock (gate)
            if (ready.Task.IsCompleted) ready = NewReadySource();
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
    }

    private int crossfadeSeconds;

    /// <summary>
    /// Songs fade out and the next one fades in, but they do not overlap as local files do: there is one player.
    /// </summary>
    public int CrossfadeSeconds
    {
        get => crossfadeSeconds;
        set
        {
            crossfadeSeconds = value;
            _ = RunAsync(player.SetCrossfadeAsync(value));
        }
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

    // mpv's volume is cubic (gain = (volume / 100)^3) and Apple's player is linear, so the same slider position would be
    // far louder here than for local files below 100%. The same curve keeps both at one loudness. Apple's player cannot
    // go above 1, so a boost past 100% plays at full volume.
    private double Gain => muted ? 0 : Math.Pow(Math.Min(volume, 100) / 100.0, 3);

    public async Task<MediaProperties> OpenAsync(string path)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!AppleMusicTrackUri.TryParse(path, out var kind, out var id))
            throw new NotSupportedException("This is not an Apple Music song or station.");

        var what = kind == AppleMusicItemKind.Station ? "station" : "song";
        SetMediaUse(idle.Use());
        Log($"Opening Apple Music {what} {id}.");
        // The catalog song is looked up while the player starts. A library song without one is tried as it is.
        var catalogId = FindCatalogSongAsync(kind, id);
        await EnsureAuthorizedAsync();
        id = await catalogId ?? id;

        var requestId = Guid.NewGuid().ToString("N");
        var load = new TaskCompletionSource<AppleMusicBridgeMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        pendingLoads[requestId] = load;
        lock (gate)
        {
            hasMedia = false;
            stationPath = null;
            completionArmed = false;
            previewChecked = false;
            isPlaying = false;
            SetClock(0, running: false);
            durationMs = 0;
        }
        try
        {
            // Sent before every song, as the page may have been started again since they were last set.
            await player.SetVolumeAsync(Gain);
            await player.SetCrossfadeAsync(crossfadeSeconds);
            await player.LoadAsync(requestId, kind, id);
            var loaded = await load.Task.WaitAsync(LoadTimeout);
            if (loaded.Kind == AppleMusicBridgeMessageKind.LoadFailed)
            {
                Log($"Apple Music could not queue {what} {id}: {loaded.Message}");
                // Another source can still play a song; nothing else plays Apple's stations.
                throw kind == AppleMusicItemKind.Station
                    ? new InvalidOperationException($"Apple Music could not play this station: {loaded.Message}")
                    : new StreamingPlaybackUnavailableException("Apple Music couldn't play this song.");
            }
            Log($"Apple Music started {what} {id} ({loaded.CatalogDurationMs / 1000} s): queued in {loaded.QueueMs} ms, started in {loaded.StartMs} ms.");
            if (loaded.Diagnostics.Length > 0) Log($"Slow start: {loaded.Diagnostics}");

            lock (gate)
            {
                hasMedia = true;
                stationPath = kind == AppleMusicItemKind.Station ? path : null;
                // The player names a station's first song before the station counts as open, so it is taken from here.
                stationSong = stationPath is null ? null : SongOf(stationPath, loaded);
                // A station never finishes: it moves on to its next song by itself.
                completionArmed = stationPath is null;
                catalogDurationMs = loaded.CatalogDurationMs;
                // The player starts the song itself; reporting it as playing stops the caller from toggling it back.
                isPlaying = true;
                SetClock(0, running: false);
                durationMs = loaded.CatalogDurationMs;
            }
            return new MediaProperties(path, loaded.Title, loaded.Artist, loaded.Album, 0, "Apple Music") { IsStream = true };
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"Apple Music took too long to start this {what}. Check your connection and try again.");
        }
        finally
        {
            pendingLoads.TryRemove(requestId, out _);
        }
    }

    // Null for a song that already has a catalog id, for one with no catalog match, and when the lookup fails or takes
    // too long: the song is then tried with the id it has.
    private static async Task<string?> FindCatalogSongAsync(AppleMusicItemKind kind, string id)
    {
        if (kind != AppleMusicItemKind.Song || !AppleMusicLink.IsLibraryId(id)) return null;
        try
        {
            var session = await Task.Run(() => StreamingSessionStore.Load(StreamingProvider.AppleMusic));
            if (!AppleMusicApi.IsUsable(session)) return null;
            return await AppleMusicLibrarySongs.FindCatalogIdAsync(session, id).WaitAsync(CatalogLookupTimeout);
        }
        catch (Exception ex) when (ex is TimeoutException or UnauthorizedAccessException or OperationCanceledException
            or System.Net.Http.HttpRequestException or System.IO.IOException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Log($"Finding the catalog song for {id} failed: {ex.Message}");
            return null;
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
            // Pausing freezes the clock now; resuming waits for the player to report that audio has restarted.
            SetClock(CurrentPositionUnsafe(), running: false);
        }
        return play ? player.PlayAsync() : player.PauseAsync();
    }

    public Task SkipAsync()
    {
        lock (gate)
            if (!hasMedia || stationPath is null) return Task.CompletedTask;
        return player.SkipAsync();
    }

    public Task StopAsync()
    {
        lock (gate)
        {
            hasMedia = false;
            stationPath = null;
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

    // The first open starts the hidden player. A page that is not signed in is started again once: the user may have
    // signed in since it loaded, and Apple's web app takes over from a light page that did not work.
    private async Task EnsureAuthorizedAsync()
    {
        await player.StartAsync(reload: false);
        if (await WaitForReadyAsync()) return;

        lock (gate) ready = NewReadySource();
        await player.StartAsync(reload: true);
        if (!await WaitForReadyAsync())
            throw new InvalidOperationException(
                "Apple Music needs you to sign in again before it can play full songs. Open Settings > Streaming services and sign in to Apple Music.");
    }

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
            throw new TimeoutException("Apple Music did not start. Check your connection and try again.");
        }
    }

    private void OnMessageReceived(object? sender, AppleMusicBridgeMessage message)
    {
        switch (message.Kind)
        {
            case AppleMusicBridgeMessageKind.Ready:
                lock (gate)
                {
                    // A later sign-in or sign-out inside the page replaces the answer the next open sees.
                    if (ready.Task.IsCompleted) ready = NewReadySource();
                    ready.TrySetResult(message.IsAuthorized);
                }
                Log($"Apple Music player ready, signed in: {message.IsAuthorized}.{(message.Message.Length > 0 ? $" {message.Message}" : "")}");
                break;
            case AppleMusicBridgeMessageKind.Session:
                OnSession(message);
                break;
            case AppleMusicBridgeMessageKind.Loaded:
            case AppleMusicBridgeMessageKind.LoadFailed:
                if (pendingLoads.TryGetValue(message.RequestId, out var load)) load.TrySetResult(message);
                break;
            case AppleMusicBridgeMessageKind.NowPlaying:
                OnNowPlaying(message);
                break;
            case AppleMusicBridgeMessageKind.State:
                OnState(message);
                break;
            case AppleMusicBridgeMessageKind.Ended:
                OnEnded();
                break;
            case AppleMusicBridgeMessageKind.WarmedUp:
                Log($"Apple Music warm-up {message.Message} ({message.StartMs} ms).");
                break;
            case AppleMusicBridgeMessageKind.Error:
                // A failure while a song is being queued is reported by its load instead.
                Log($"Apple Music player error: {message.Message}");
                if (pendingLoads.IsEmpty) Failed?.Invoke(this, $"Apple Music stopped playing: {message.Message}");
                break;
        }
    }

    // Apple's web app renews the sign-in; saving it keeps the light player and the app's other requests signed in.
    private static void OnSession(AppleMusicBridgeMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.DeveloperToken) || string.IsNullOrWhiteSpace(message.UserToken)) return;
        var saved = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        var renewed = new StreamingSession(StreamingProvider.AppleMusic, message.DeveloperToken, message.UserToken,
            string.IsNullOrWhiteSpace(message.Storefront) ? saved?.Storefront : message.Storefront);
        if (renewed == saved) return;
        StreamingSessionStore.Refresh(renewed);
        Log("Apple Music sign-in renewed.");
    }

    private void OnState(AppleMusicBridgeMessage message)
    {
        bool previewOnly;
        lock (gate)
        {
            if (!hasMedia) return;
            var position = AppleMusicPlaybackRules.ReconcilePosition(
                CurrentPositionUnsafe(), message.PositionMs, clockRunning, message.IsPlaying);
            isPlaying = message.IsPlaying;
            SetClock(position, running: message.IsPlaying);
            if (message.DurationMs > 0) durationMs = message.DurationMs;
            previewOnly = !previewChecked && message.DurationMs > 0 &&
                          AppleMusicPlaybackRules.IsPreviewOnly(catalogDurationMs, message.DurationMs);
            if (message.DurationMs > 0) previewChecked = true;
            if (previewOnly)
            {
                hasMedia = false;
                completionArmed = false;
            }
        }
        if (!previewOnly) return;
        Log($"Apple Music played a {message.DurationMs / 1000} s preview instead of the full song.");
        _ = RunAsync(player.StopAsync());
        Failed?.Invoke(this,
            "Apple Music only offered a 30-second preview. Check that your Apple Music subscription is active, then sign in again in Settings > Streaming services.");
    }

    // Each song a station moves on to starts its own clock and its own preview check.
    private void OnNowPlaying(AppleMusicBridgeMessage message)
    {
        NowPlayingChange song;
        lock (gate)
        {
            if (stationPath is null || !hasMedia) return;
            stationSong = song = SongOf(stationPath, message);
            catalogDurationMs = message.CatalogDurationMs;
            durationMs = message.CatalogDurationMs;
            previewChecked = false;
            SetClock(0, running: false);
        }
        NowPlayingChanged?.Invoke(this, song);
    }

    private static NowPlayingChange SongOf(string station, AppleMusicBridgeMessage message) => new(station, message.Title, message.Artist, message.Album,
        string.IsNullOrWhiteSpace(message.ArtworkUrl) ? null : message.ArtworkUrl);

    // Apple's player can report a finished song more than once (the song ends, then the queue completes).
    private void OnEnded()
    {
        lock (gate)
        {
            if (!completionArmed) return;
            completionArmed = false;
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

    private async Task RunAsync(Task command)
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
        player.MessageReceived -= OnMessageReceived;
        StreamingSessionStore.SessionChanged -= OnSessionChanged;
        foreach (var load in pendingLoads.Values) load.TrySetCanceled();
        player.Dispose();
    }
}
