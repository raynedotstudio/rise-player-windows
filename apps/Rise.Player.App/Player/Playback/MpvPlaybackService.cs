using System;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public class MpvPlaybackService : IPlaybackService, IPlaybackWarmUp, IVisualisationPlaybackService, IPlaybackCompletionSource, IAdvancedPlaybackService, IPlaybackTrackService, ICrossfadePlayback
{
    private const int EventShutdown = 1;
    private const int EventEndFile = 7;
    private const int EventFileLoaded = 8;
    private const int EventVideoReconfig = 17;
    private const int EndReasonEof = 0;
    private const int EndReasonError = 4;
    private const int MpvPropertyUnavailable = -10;
    private readonly IStreamingService streaming;
    private readonly object gate = new();
    private readonly object renderGate = new();
    private readonly SemaphoreSlim openGate = new(1, 1);
    // Each open gets a number; a newer one cancels the older one's stream resolution and makes it
    // give up before loading, so skipping quickly never loads every track in between.
    private int openRequest;
    private CancellationTokenSource? openCancellation;
    private volatile int renderWidth = 640;
    private volatile int renderHeight = 480;
    internal AudioVisualisation RenderVisualisation { get; private set; }
    private IntPtr player;
    private IntPtr renderContext;
    private GpuRenderDevice? gpuDevice;
    private volatile bool rendersOnGpu;
    private IntPtr gpuFramebuffer;
    private IntPtr gpuNoTimingWait;
    private MpvNative.RenderParam[]? gpuRenderParameters;
    private bool sphericalShaderActive;
    private Thread? eventThread;
    private TaskCompletionSource<bool>? loadCompletion;
    private MidiPlayer? midi;
    private Timer? midiCompletionTimer;
    private string currentPath = "";
    private volatile bool disposed;
    private volatile bool stopping;
    private bool midiCompletionRaised;
    private bool midiWasPlaying;
    private int volume = 100;
    private int volumeBoostPercent;
    private long parsedDuration;
    private int crossfadeSeconds;
    private double fadeGain = 1;
    private bool fadeOutStarted;
    private Timer? fadeTimer;
    private long fadeStartTicks;
    private double fadeFrom;
    private double fadeTo;
    private int fadeDurationMs;
    private IntPtr overlapPlayer;
    private string nextPath = "";
    private bool overlapActive;
    private bool overlapSwapped;
    private bool suppressCompleted;
    private bool awaitingSwapLoad;
    private bool overlapFinishing;
    private string overlapPath = "";
    private Timer? overlapSwapTimer;
    private const int OverlapFinishMs = 250;
    private const int GaplessFallbackMs = 1000;
    // Next track appended to mpv's playlist so it plays on without a reload (gapless): a local
    // file, or a YouTube Music track whose direct stream is already extracted.
    private string queuedPath = "";
    private bool queuedPending;
    private bool gaplessEofPending;
    private Timer? gaplessFallbackTimer;
    private readonly ConcurrentDictionary<string, EmbeddedArtwork.Result> artworkCache = new(StringComparer.OrdinalIgnoreCase);
    private string lastReferrer = "";
    private string lastAudioBuffer = "0.05";
    private string lastCache = "auto";
    private string lastAlang = "";
    private string lastSlang = "";
    private AudioVisualisation? lastVisualisation;

    internal MpvPlaybackService(IStreamingService? streaming = null) =>
        this.streaming = streaming ?? StreamingService.Instance;

    public event EventHandler<string>? Failed;
    public event EventHandler? Completed;
    public event EventHandler<string>? TrackAdvanced;
    public event EventHandler<(int Width, int Height)>? VideoSizeChanged;

    internal bool IsDisposed => disposed;

    internal void ReportVideoRendererFailure(Exception exception)
    {
        RenderDiagnostics.Write($"renderer failure: {exception}");
        RaiseFailed($"mpv video renderer failed: {exception.Message}");
    }

    public bool CanSetVolume { get { lock (gate) return midi == null; } }

    public int Volume
    {
        get
        {
            lock (gate) return volume;
        }
        set
        {
            lock (gate)
            {
                ThrowIfDisposed();
                volume = Math.Clamp(value, 0, MaxVolume);
                ApplyEffectiveVolume();
            }
        }
    }

    // Read from mpv itself, so a mute set from the console or a key binding is seen too.
    public bool IsMuted
    {
        get => MpvValues.IsEnabled(ReadProperty("mute"));
        set => WriteProperty("mute", MpvValues.ToFlag(value));
    }

    public int CrossfadeSeconds
    {
        get { lock (gate) return crossfadeSeconds; }
        set { lock (gate) crossfadeSeconds = Math.Clamp(value, 0, PlayerSettings.MaxCrossfadeSeconds); }
    }

    // mpv's volume-max is raised to this ceiling at startup, so values above 100 are honoured.
    private const int MaxVolumeCeiling = 200;

    private int MaxVolume => 100 + volumeBoostPercent;

    // Sets the extra gain above 100% (0-100, step 25). Takes effect on the next volume update.
    public int VolumeBoostPercent
    {
        get { lock (gate) return volumeBoostPercent; }
        set
        {
            lock (gate)
            {
                volumeBoostPercent = Math.Clamp(value, 0, MaxVolumeCeiling - 100);
                volume = Math.Clamp(volume, 0, MaxVolume);
                ApplyEffectiveVolume();
            }
        }
    }

    private void ApplyEffectiveVolume()
    {
        if (player == IntPtr.Zero || midi != null) return;
        var effective = Math.Clamp(Math.Round(volume * fadeGain), 0, MaxVolume);
        Check(MpvNative.mpv_set_property_string(player, "volume", effective.ToString(CultureInfo.InvariantCulture)), "set volume");
        if (overlapActive && overlapPlayer != IntPtr.Zero)
        {
            var incoming = Math.Clamp(Math.Round(volume * (1 - fadeGain)), 0, MaxVolume);
            Check(MpvNative.mpv_set_property_string(overlapPlayer, "volume", incoming.ToString(CultureInfo.InvariantCulture)), "set overlap volume");
        }
    }

    private void StartFade(double from, double to, int durationMs)
    {
        StopFade();
        fadeFrom = from;
        fadeTo = to;
        fadeDurationMs = Math.Max(1, durationMs);
        fadeGain = from;
        fadeStartTicks = Environment.TickCount64;
        ApplyEffectiveVolume();
        fadeTimer = new Timer(_ => TickFade(), null, 0, 50);
    }

    private void StopFade()
    {
        fadeTimer?.Dispose();
        fadeTimer = null;
    }

    private void TickFade()
    {
        lock (gate)
        {
            if (disposed || fadeTimer == null) return;
            var t = Math.Clamp((Environment.TickCount64 - fadeStartTicks) / (double)fadeDurationMs, 0, 1);
            fadeGain = fadeFrom + (fadeTo - fadeFrom) * t;
            try { ApplyEffectiveVolume(); } catch { }
            if (t >= 1)
            {
                StopFade();
                if (overlapFinishing) FinishOverlap();
            }
        }
    }

    // Fade-out: ramp to silence over the last crossfadeSeconds of the current track.
    // Fade-in: ramp up from silence after a new track is loaded.
    private void MaybeStartFadeOut(long positionMs, long durationMs)
    {
        if (crossfadeSeconds <= 0 || fadeOutStarted || fadeTimer != null || durationMs <= 0 || midi != null) return;
        var remaining = durationMs - positionMs;
        if (remaining <= 0 || remaining > crossfadeSeconds * 1000L) return;
        fadeOutStarted = true;
        if (TryStartOverlap((int)remaining)) return;
        StartFade(fadeGain, 0, (int)remaining);
    }

    public void SetNextPath(string? path)
    {
        PreloadTrack(path);
        // File-system checks run before taking the lock so playback callbacks are not held up.
        var candidate = !string.IsNullOrEmpty(path) && IsGaplessCandidate(path);
        lock (gate)
        {
            nextPath = path ?? "";
            queuedPending = !string.IsNullOrEmpty(nextPath) && crossfadeSeconds <= 0 && candidate;
            // The current track is usually already loaded by now, so EventFileLoaded will not run again.
            if (queuedPending && player != IntPtr.Zero && !IsTrue(MpvNative.GetProperty(player, "idle-active")))
                QueueGaplessNext();
        }
    }

    public void PreloadTrack(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (MediaSource.IsStream(path))
        {
            _ = streaming.PreparePlaybackAsync(path);
            return;
        }
        if (MediaSource.IsDisc(path) || MediaSource.IsMidi(path) || IsVideoPath(path) || artworkCache.ContainsKey(path))
            return;

        _ = Task.Run(() =>
        {
            try
            {
                if (!File.Exists(path)) return;
                if (artworkCache.Count >= 12) artworkCache.Clear();
                artworkCache[path] = EmbeddedArtwork.Read(path);
            }
            catch { /* Preload is best-effort. */ }
        });
    }

    private bool IsGaplessCandidate(string path) =>
        MediaSource.IsYouTubeMusic(path)
            ? streaming.CachedDirectAudio(path) is not null
            : File.Exists(path) && !MediaSource.IsStream(path) && !MediaSource.IsDisc(path)
              && !MediaSource.IsMidi(path) && !IsVideoPath(path);

    // Appends the pending next track to mpv's playlist while the current track plays.
    private void QueueGaplessNext()
    {
        if (!queuedPending || player == IntPtr.Zero || midi != null || overlapActive || disposed) return;
        queuedPending = false;
        if (nextPath == queuedPath) return;
        // playlist-clear keeps the playing entry and drops any earlier queued one.
        MpvNative.Command(player, "playlist-clear");
        if (MediaSource.IsYouTubeMusic(nextPath))
        {
            queuedPath = "";
            if (streaming.CachedDirectAudio(nextPath) is not { } direct) return;
            try { LoadFile(nextPath, musicTrack: true, direct, "append"); }
            catch (InvalidOperationException) { return; }
            queuedPath = nextPath;
            return;
        }
        queuedPath = MpvNative.Command(player, "loadfile", nextPath, "append") < 0 ? "" : nextPath;
    }

    // Plays the incoming track on a secondary audio-only handle while the primary fades out.
    // At the end of the fade the primary takes over the incoming track and the outgoing EOF is
    // suppressed, so the queue advances once through TrackAdvanced.
    private bool TryStartOverlap(int durationMs)
    {
        if (string.IsNullOrEmpty(nextPath) || !File.Exists(nextPath) || MediaSource.IsStream(nextPath)
            || MediaSource.IsDisc(nextPath) || MediaSource.IsMidi(nextPath) || IsVideoPath(nextPath)) return false;
        try
        {
            var handle = MpvNative.mpv_create();
            if (handle == IntPtr.Zero) return false;
            overlapPlayer = handle;
            SetOverlapOption("config", "no");
            SetOverlapOption("terminal", "no");
            SetOverlapOption("video", "no");
            SetOverlapOption("input-default-bindings", "no");
            SetOverlapOption("osc", "no");
            SetOverlapOption("ytdl", "no");
            SetOverlapOption("volume-max", MaxVolumeCeiling.ToString(CultureInfo.InvariantCulture));
            if (MpvNative.mpv_initialize(handle) < 0) throw new InvalidOperationException("overlap init");
            Check(MpvNative.mpv_set_property_string(handle, "volume", "0"), "set overlap volume");
            Check(MpvNative.mpv_set_property_string(handle, "pause", "yes"), "pause overlap");
            Check(MpvNative.Command(handle, "loadfile", nextPath, "replace"), "load overlap track");
            Check(MpvNative.mpv_set_property_string(handle, "pause", "no"), "resume overlap");
            overlapPath = nextPath;
            overlapActive = true;
            overlapSwapped = false;
            suppressCompleted = true;
            StartFade(fadeGain, 0, durationMs);
            overlapSwapTimer = new Timer(_ => SwapToOverlap(), null, durationMs, Timeout.Infinite);
            return true;
        }
        catch
        {
            DestroyOverlap();
            return false;
        }
    }

    private void SetOverlapOption(string name, string value) =>
        Check(MpvNative.mpv_set_option_string(overlapPlayer, name, value), $"set overlap option '{name}'");

    private void SwapToOverlap()
    {
        lock (gate)
        {
            if (disposed || !overlapActive || overlapSwapped) return;
            overlapSwapped = true;
            var position = overlapPlayer == IntPtr.Zero ? 0 : GetDouble(overlapPlayer, "time-pos");
            try
            {
                // The primary reloads the incoming track silently at the secondary's position.
                // The fade-in after load ramps it up while the secondary ramps down.
                StopFade();
                fadeGain = 0;
                ApplyEffectiveVolume();
                currentPath = overlapPath;
                awaitingSwapLoad = true;
                var start = "start=" + position.ToString("F3", CultureInfo.InvariantCulture);
                Check(MpvNative.Command(player, "loadfile", overlapPath, "replace", "-1", start), "hand off crossfade");
            }
            catch (Exception ex)
            {
                CancelOverlap();
                RaiseFailed($"Crossfade hand-off failed: {ex.Message}");
            }
        }
    }

    private void FinishOverlap()
    {
        overlapFinishing = false;
        DestroyOverlap();
        fadeOutStarted = false;
        fadeGain = 1;
        ApplyEffectiveVolume();
    }

    // Abandons an in-progress overlap and restores normal playback on the primary.
    private void CancelOverlap()
    {
        if (!overlapActive) return;
        StopFade();
        DestroyOverlap();
        suppressCompleted = false;
        fadeGain = 1;
        ApplyEffectiveVolume();
    }

    private void DestroyOverlap()
    {
        overlapSwapTimer?.Dispose();
        overlapSwapTimer = null;
        if (overlapPlayer != IntPtr.Zero)
        {
            MpvNative.mpv_terminate_destroy(overlapPlayer);
            overlapPlayer = IntPtr.Zero;
        }
        overlapActive = false;
        overlapSwapped = false;
        awaitingSwapLoad = false;
        overlapFinishing = false;
    }

    // Builds MediaProperties for the track the primary already has loaded, without reopening it.
    public MediaProperties CurrentProperties(string path)
    {
        // Only the mpv reads need the lock. File and artwork I/O happens outside it so playback is not blocked.
        string mpvTitle, mpvArtist, mpvAlbum, tracks;
        lock (gate)
        {
            mpvTitle = FirstNonEmpty(MpvNative.GetProperty(player, "metadata/title"),
                MpvNative.GetProperty(player, "media-title"));
            mpvArtist = MpvNative.GetProperty(player, "metadata/artist");
            mpvAlbum = MpvNative.GetProperty(player, "metadata/album");
            tracks = ReadTracks();
        }
        if (AudioCdRegistry.TryGetTrack(path, out var cd))
        {
            return new MediaProperties(path, cd.Title, cd.Artist, cd.Album, 0, tracks)
            {
                IsVideo = false,
                IsStream = false,
                AlbumArt = cd.Artwork,
            };
        }
        var stream = MediaSource.IsStream(path) || MediaSource.IsDisc(path);
        var file = stream ? null : new FileInfo(path);
        var title = FirstNonEmpty(mpvTitle, MediaSource.DisplayName(path));
        var artwork = stream ? new EmbeddedArtwork.Result(null, null, "") : EmbeddedArtwork.Read(path);
        if (streaming.TryGet(path, out var remote))
        {
            return new MediaProperties(path, remote.Title, remote.Artist, remote.Album, 0, tracks)
            {
                IsVideo = false,
                IsStream = true,
                AlbumArt = streaming.GetCachedArtwork(path),
            };
        }
        return new MediaProperties(path, title, mpvArtist, mpvAlbum, file is { Exists: true } ? file.Length : 0, tracks)
        {
            IsVideo = false,
            IsStream = stream,
            AlbumArt = artwork.Data,
            ArtworkError = artwork.Error
        };
    }

    private void RaiseVideoSizeChanged((int Width, int Height) size)
    {
        try { VideoSizeChanged?.Invoke(this, size); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private void RaiseTrackAdvanced(string path)
    {
        try { TrackAdvanced?.Invoke(this, path); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    /// <summary>
    /// mpv and its renderer exist. They take about 30 MB, so they are only made for the first thing mpv plays, which may
    /// be never for someone who streams. Comes on any thread, and handlers must not wait for another one.
    /// </summary>
    internal event EventHandler? RendererCreated;

    internal bool HasRenderer
    {
        get
        {
            lock (gate) return !disposed && player != IntPtr.Zero;
        }
    }

    internal bool Render(MpvNative.RenderParam[] parameters)
    {
        lock (renderGate)
        {
            if (renderContext == IntPtr.Zero || (MpvNative.mpv_render_context_update(renderContext) & 1) == 0) return false;
            var error = MpvNative.mpv_render_context_render(renderContext, parameters);
            if (error < 0)
                throw new InvalidOperationException($"mpv software rendering failed: {MpvNative.ErrorMessage(error)} (mpv error {error}).");
            return true;
        }
    }

    // Renders the current frame into a Direct3D 11 texture. Returns false when mpv has no new frame and force is not set.
    internal bool RenderToTexture(IntPtr texture, bool force)
    {
        lock (renderGate)
        {
            if (!rendersOnGpu || renderContext == IntPtr.Zero || gpuRenderParameters == null) return false;
            // The core waits for update() to be called, so it is always called, even when a redraw is forced.
            var updated = (MpvNative.mpv_render_context_update(renderContext) & 1) != 0;
            if (!updated && !force) return false;
            Marshal.WriteIntPtr(gpuFramebuffer, texture);
            var error = MpvNative.mpv_render_context_render(renderContext, gpuRenderParameters);
            if (error < 0)
                throw new InvalidOperationException($"mpv Direct3D 11 rendering failed: {MpvNative.ErrorMessage(error)} (mpv error {error}).");
            return true;
        }
    }

    // Stretch ignores the aspect ratio, Fill crops to cover, and every other mode letterboxes.
    internal void ApplyVideoFit(VideoFitMode mode)
    {
        lock (gate)
        {
            if (!rendersOnGpu || player == IntPtr.Zero) return;
            Check(MpvNative.mpv_set_property_string(player, "panscan", mode == VideoFitMode.Fill ? "1" : "0"), "set video fill");
            Check(MpvNative.mpv_set_property_string(player, "keepaspect", mode == VideoFitMode.Stretch ? "no" : "yes"), "set video aspect");
        }
    }

    private static string SphericalShaderPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders", "mpv360.glsl");

    internal void SetSphericalView(bool enabled, SphericalView view)
    {
        lock (gate)
        {
            if (disposed || player == IntPtr.Zero) return;
            var wanted = enabled && rendersOnGpu;
            if (wanted && !sphericalShaderActive)
                Check(MpvNative.Command(player, "change-list", "glsl-shaders", "append", SphericalShaderPath), "enable 360 shader");
            else if (!wanted && sphericalShaderActive)
                Check(MpvNative.Command(player, "change-list", "glsl-shaders", "remove", SphericalShaderPath), "disable 360 shader");
            sphericalShaderActive = wanted;
            if (wanted)
                Check(MpvNative.Command(player, "change-list", "glsl-shader-opts", "add", view.ToMpvShaderOptions()), "set 360 view");
        }
    }

    internal void GetRenderSize(out int width, out int height)
    {
        width = renderWidth;
        height = renderHeight;
    }

    private void UpdateRenderSize()
    {
        if (!int.TryParse(MpvNative.GetProperty(player, "dwidth"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sourceWidth)
            || !int.TryParse(MpvNative.GetProperty(player, "dheight"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sourceHeight)
            || sourceWidth <= 0 || sourceHeight <= 0) return;
        var rotation = GetDouble("video-out-params/rotate");
        if (rotation is 90 or 270) (sourceWidth, sourceHeight) = (sourceHeight, sourceWidth);
        RaiseVideoSizeChanged((sourceWidth, sourceHeight));
        var scale = Math.Min(1d, Math.Min(1920d / sourceWidth, 1080d / sourceHeight));
        renderWidth = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        renderHeight = Math.Max(1, (int)Math.Round(sourceHeight * scale));
    }

    public Task<MediaProperties> OpenAsync(string path) => OpenAsync(path, AudioVisualisation.AlbumArt);

    // Creates libmpv ahead of the first open, so the first file does not pay for initialisation.
    public void WarmUp() => Task.Run(() =>
    {
        try
        {
            lock (gate)
            {
                ThrowIfDisposed();
                EnsurePlayer();
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
    });

    public async Task<MediaProperties> OpenAsync(string path, AudioVisualisation visualisation, long position = 0, bool paused = false)
    {
        if (!Enum.IsDefined(visualisation)) throw new ArgumentOutOfRangeException(nameof(visualisation));
        if (!MediaSource.IsSupported(path) || MediaSource.PlaysInService(path)) throw new NotSupportedException("Unsupported media source.");
        if (MediaSource.IsStream(path)) path = MediaSource.ValidateStream(path);
        var request = Interlocked.Increment(ref openRequest);
        var cancellation = new CancellationTokenSource();
        Interlocked.Exchange(ref openCancellation, cancellation)?.Cancel();
        lock (gate)
        {
            loadCompletion?.TrySetCanceled();
            loadCompletion = null;
        }
        try
        {
            // Stream resolution runs before the open gate, so it overlaps the previous track's
            // load and a newer open cancels it instead of waiting behind it.
            var source = MediaSource.IsStream(path) ? await PrepareStreamAsync(path, cancellation.Token).ConfigureAwait(false) : null;
            var (props, error) = await Task.Run(() => TryOpenCore(path, source, request, visualisation, position, paused)).ConfigureAwait(false);
            if (error != null) throw error;
            return props!;
        }
        finally
        {
            if (Interlocked.CompareExchange(ref openCancellation, null, cancellation) == cancellation) cancellation.Dispose();
        }
    }

    // What a stream opens as: a resolved page or manifest URL, or for a YouTube Music track the
    // direct audio stream yt-dlp extracted (usually ahead of time), so mpv skips its own yt-dlp run.
    private sealed record PreparedStream(string MediaUrl, string? Referer, DirectStream? Direct);

    private async Task<PreparedStream> PrepareStreamAsync(string path, CancellationToken cancellationToken)
    {
        if (MediaSource.IsYouTubeMusic(path))
        {
            var direct = streaming.CachedDirectAudio(path)
                ?? await streaming.ResolveDirectAudioAsync(path, cancellationToken).ConfigureAwait(false);
            if (direct is null) AppLog.Append("streaming.log", $"No direct stream for {path}; mpv's yt-dlp hook will open it.");
            return new PreparedStream(direct?.Url ?? path, null, direct);
        }
        var resolved = await streaming.ResolveDirectStreamAsync(path, cancellationToken).ConfigureAwait(false);
        if (resolved.Error != null)
        {
            AppLog.Append("streaming.log", $"StreamResolver error for {path}: {resolved.Error}");
            throw new InvalidOperationException(resolved.Error);
        }
        return new PreparedStream(resolved.MediaUrl, resolved.RefererUrl, null);
    }

    private (MediaProperties? Props, Exception? Error) TryOpenCore(
        string path, PreparedStream? source, int request, AudioVisualisation visualisation, long position, bool paused)
    {
        try { return (OpenCore(path, source, request, visualisation, position, paused), null); }
        catch (Exception ex) { return (null, ex); }
    }

    private MediaProperties OpenCore(string path, PreparedStream? source, int request, AudioVisualisation visualisation, long position, bool paused)
    {
        openGate.Wait();
        // A newer open arrived while this one waited: leave the player to it.
        if (request != Volatile.Read(ref openRequest))
        {
            openGate.Release();
            throw new OperationCanceledException("Playback load was superseded.");
        }
        try
        {
            var stream = MediaSource.IsStream(path);
            var audioCd = DiscHelper.IsAudioCdUri(path);
            var disc = MediaSource.IsDisc(path);
            FileInfo? file = null;
            if (!stream && !disc)
            {
                file = new FileInfo(path);
                if (!file.Exists) throw new FileNotFoundException("The media file no longer exists.", path);
            }
            var fullPath = file?.FullName ?? path;
            var displayName = MediaSource.DisplayName(fullPath);
            string? referer = null;
            string? discDevice = null;
            var mediaUrl = fullPath;
            var musicTrack = stream && MediaSource.IsYouTubeMusic(path);
            var direct = source?.Direct;
            if (stream && source is not null)
            {
                mediaUrl = source.MediaUrl;
                // A YouTube Music track keeps its watch URL as its identity; the direct URL only plays it.
                if (!musicTrack) fullPath = mediaUrl;
                referer = source.Referer;
            }
            else if (audioCd)
            {
                if (!DiscHelper.TryParseAudioCdUri(fullPath, out var device, out var trackNumber) || trackNumber is null)
                    throw new InvalidOperationException("Audio CD track URI is missing its track number.");
                mediaUrl = CdStreamProtocol.BuildUri(device, trackNumber.Value);
            }
            else if (disc)
            {
                (mediaUrl, discDevice) = DiscHelper.ParseDiscUri(fullPath);
                fullPath = mediaUrl;
            }
            else if (Path.GetExtension(fullPath).Equals(".iso", StringComparison.OrdinalIgnoreCase))
            {
                disc = true;
                discDevice = fullPath;
                fullPath = "dvd://";
                mediaUrl = fullPath;
            }
            RenderDiagnostics.Write($"open begin {displayName}");
            var remote = stream;
            AudioCdTrackMetadata? cdMetadata = null;
            if (audioCd) AudioCdRegistry.TryGetTrack(fullPath, out cdMetadata);
            var knownVideo = !remote && !audioCd && IsVideoPath(fullPath);
            // Read embedded artwork in parallel with mpv initialization/loadfile (or hit preloaded cache).
            EmbeddedArtwork.Result? cachedArtwork = null;
            Task<EmbeddedArtwork.Result>? artworkTask = null;
            if (!audioCd && !remote && !disc && !knownVideo)
            {
                if (artworkCache.TryGetValue(fullPath, out var hit))
                    cachedArtwork = hit;
                else
                    artworkTask = Task.Run(() => EmbeddedArtwork.Read(fullPath));
            }
            var isVideo = disc
                ? !audioCd
                : knownVideo;
            TaskCompletionSource<bool> completion;

            lock (gate)
            {
                ThrowIfDisposed();
                if (MediaSource.IsMidi(fullPath))
                {
                    StopCurrent();
                    currentPath = fullPath;
                    midi = new MidiPlayer();
                    midi.Open(fullPath);
                    midiCompletionRaised = false;
                    midiWasPlaying = true;
                    midiCompletionTimer = new Timer(CheckMidiCompletion, null, 200, 200);
                    return new MediaProperties(fullPath, displayName, "", "", file?.Length ?? 0, "MIDI (Windows sequencer)");
                }
                if (midi != null) StopCurrent();
                currentPath = fullPath;

                EnsurePlayer();
                var nextReferrer = referer ?? "";
                if (nextReferrer != lastReferrer)
                {
                    MpvNative.mpv_set_property_string(player, "referrer", nextReferrer);
                    lastReferrer = nextReferrer;
                }
                if (disc && !audioCd && !string.IsNullOrEmpty(discDevice))
                {
                    var deviceProperty = mediaUrl.StartsWith("bd", StringComparison.OrdinalIgnoreCase) ? "bluray-device"
                        : mediaUrl.StartsWith("dvd", StringComparison.OrdinalIgnoreCase) ? "dvd-device" : "";
                    if (deviceProperty.Length > 0)
                        MpvNative.mpv_set_property_string(player, deviceProperty, discDevice);
                }
                var effect = (stream && !musicTrack) || isVideo ? AudioVisualisation.AlbumArt : visualisation;
                RenderVisualisation = effect;
                if (lastVisualisation != effect)
                {
                    SetLavfiGraph(effect);
                    lastVisualisation = effect;
                }
                // Optical reads can briefly stall on scratched media, so audio CDs get a larger output buffer.
                var targetAudioBuffer = audioCd ? "0.5" : "0.05";
                if (targetAudioBuffer != lastAudioBuffer)
                {
                    MpvNative.mpv_set_property_string(player, "audio-buffer", targetAudioBuffer);
                    lastAudioBuffer = targetAudioBuffer;
                }
                // A disc is read ahead like a stream, because its drive can stall. "auto" does so for network sources only.
                var targetCache = disc || audioCd ? "yes" : "auto";
                if (targetCache != lastCache)
                {
                    MpvNative.mpv_set_property_string(player, "cache", targetCache);
                    lastCache = targetCache;
                }
                Check(MpvNative.mpv_set_property_string(player, "pause", paused ? "yes" : "no"), "set pause state");
                completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                loadCompletion = completion;
                StopFade();
                fadeGain = 1;
                fadeOutStarted = false;
                ApplyEffectiveVolume();
                var switchPreloaded = (!remote || musicTrack) && !disc && !audioCd && !paused && position == 0 && crossfadeSeconds <= 0
                    && string.Equals(queuedPath, fullPath, StringComparison.OrdinalIgnoreCase);
                if (!switchPreloaded)
                    ClearGapless();
                if (!remote && !disc)
                {
                    // Preferred languages let mpv pick matching tracks on load. Empty leaves mpv's own choice in place.
                    var (audioLangs, subLangs) = PlayerSettingsStore.Instance.LoadPreferredTrackLanguages();
                    if (audioLangs != lastAlang)
                    {
                        MpvNative.mpv_set_property_string(player, "alang", audioLangs);
                        lastAlang = audioLangs;
                    }
                    if (subLangs != lastSlang)
                    {
                        MpvNative.mpv_set_property_string(player, "slang", subLangs);
                        lastSlang = subLangs;
                    }
                }
                if (switchPreloaded)
                {
                    queuedPath = "";
                    Check(MpvNative.Command(player, "playlist-next"), "switch to preloaded track");
                }
                else
                {
                    LoadFile(mediaUrl, musicTrack, direct, "replace");
                }
                if (stream) AppLog.Append("streaming.log", $"mpv loadfile sent for {displayName}{(direct is null ? "" : " (direct stream)")}");
                RenderDiagnostics.Write("loadfile sent");
                if (crossfadeSeconds > 0 && !remote && !disc) StartFade(0, 1, crossfadeSeconds * 1000);
            }

            try
            {
                WaitForLoad(completion, displayName, stream);
            }
            catch (InvalidOperationException ex) when (direct is not null)
            {
                // An extracted stream can be refused (an expired or client-bound signature). Drop it and
                // let mpv's own yt-dlp hook open the watch URL instead.
                AppLog.Append("streaming.log", $"Direct stream failed for {displayName} ({ex.Message}); retrying through yt-dlp.");
                streaming.ForgetDirectAudio(path);
                lock (gate)
                {
                    ThrowIfDisposed();
                    completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    loadCompletion = completion;
                    LoadFile(path, musicTrack, null, "replace");
                }
                WaitForLoad(completion, displayName, stream);
            }
            if (stream) AppLog.Append("streaming.log", $"mpv file loaded for {displayName}");
            RenderDiagnostics.Write("file loaded");

            var artwork = audioCd
                ? new EmbeddedArtwork.Result(false, cdMetadata?.Artwork, "")
                : cachedArtwork ?? (artworkTask is not null
                    ? artworkTask.GetAwaiter().GetResult()
                    : new EmbeddedArtwork.Result(null, null, ""));
            if (!disc && !remote && !isVideo && artwork.IsVideo == true)
                isVideo = true;

            lock (gate)
            {
                ThrowIfDisposed();
                if (remote)
                {
                    isVideo = !musicTrack && (GetAvailableFeatures() & PlaybackRequirement.Video) != 0;
                    if (!isVideo && visualisation != AudioVisualisation.AlbumArt)
                    {
                        RenderVisualisation = visualisation;
                        SetLavfiGraph(visualisation);
                    }
                }
                if (position > 0 && IsTrue(MpvNative.GetProperty(player, "seekable"))) SetDouble("time-pos", position / 1000d);
                Check(MpvNative.mpv_set_property_string(player, "pause", paused ? "yes" : "no"), "set pause state");
                parsedDuration = ToMilliseconds(GetDouble("duration"));
                var title = cdMetadata is not null
                    ? cdMetadata.Title
                    : FirstNonEmpty(MpvNative.GetProperty(player, "metadata/title"),
                        remote ? "" : MpvNative.GetProperty(player, "media-title"), displayName);
                var artist = cdMetadata?.Artist ?? MpvNative.GetProperty(player, "metadata/artist");
                var album = cdMetadata?.Album ?? MpvNative.GetProperty(player, "metadata/album");
                var tracks = ReadTracks();
                return new MediaProperties(fullPath, title, artist, album, file?.Length ?? 0, tracks)
                {
                    IsVideo = isVideo,
                    IsStream = stream,
                    IsSpherical = isVideo && file != null && SphericalVideoDetector.IsSpherical(file.FullName),
                    AlbumArt = isVideo ? null : artwork.Data,
                    ArtworkError = artwork.Error
                };
            }
        }
        catch
        {
            lock (gate)
            {
                if (!disposed) StopCurrent();
            }
            throw;
        }
        finally { openGate.Release(); }
    }

    // Sends loadfile. A YouTube Music track opens its extracted direct stream with the user agent its
    // signature is bound to and without the yt-dlp hook; without one, the hook extracts audio only.
    private void LoadFile(string mediaUrl, bool musicTrack, DirectStream? direct, string mode)
    {
        if (direct is not null)
        {
            var options = direct.UserAgent is { Length: > 0 } agent
                ? $"ytdl=no,user-agent=%{System.Text.Encoding.UTF8.GetByteCount(agent)}%{agent}"
                : "ytdl=no";
            Check(MpvNative.Command(player, "loadfile", direct.Url, mode, "-1", options), "load media");
        }
        else if (musicTrack && MediaSource.IsYouTube(mediaUrl))
        {
            Check(MpvNative.Command(player, "loadfile", mediaUrl, mode, "-1", "ytdl-format=bestaudio/best"), "load media");
        }
        else
        {
            Check(MpvNative.Command(player, "loadfile", mediaUrl, mode), "load media");
        }
    }

    private static void WaitForLoad(TaskCompletionSource<bool> completion, string displayName, bool stream)
    {
        if (Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(45))).GetAwaiter().GetResult() != completion.Task)
        {
            if (stream) AppLog.Append("streaming.log", $"mpv loadfile TIMEOUT after 45s for {displayName}");
            throw new TimeoutException($"mpv did not finish loading '{displayName}' within 45 seconds.");
        }
        if (completion.Task.IsCanceled)
            throw new OperationCanceledException("Playback load was superseded.");
        completion.Task.GetAwaiter().GetResult();
    }

    // Render directly to a D3D11 SwapChainPanel on a dedicated background render thread, falling back to CPU if unavailable.
    private const bool GpuRenderingEnabled = true;

    internal bool RendersOnGpu => rendersOnGpu;
    internal GpuRenderDevice? GpuDevice => gpuDevice;

    private void EnsurePlayer()
    {
        if (player != IntPtr.Zero) return;
        player = MpvNative.mpv_create();
        if (player == IntPtr.Zero) throw new InvalidOperationException("mpv_create failed to allocate a player instance.");

        try
        {
            gpuDevice ??= GpuRenderingEnabled ? GpuRenderDevice.TryCreate() : null;
            SetOption("config", "no");
            SetOption("terminal", "no");
            SetOption("vo", "libmpv");
            SetOption("hwdec", gpuDevice != null ? "auto-copy" : "no");
            if (gpuDevice != null) SetOption("gpu-api", "d3d11");
            SetOption("input-default-bindings", "no");
            SetOption("input-vo-keyboard", "no");
            SetOption("osc", "no");
            SetOption("network-timeout", "10");
            // The app shows covers itself. Without this, mpv decodes a song's embedded cover as a video at full size,
            // which holds about 170 MB for a 3000 x 3000 picture that is never seen.
            SetOption("audio-display", "no");
            SetOption("demuxer-readahead-secs", "10");
            SetOption("video-timing-offset", "0");
            SetOption("hls-bitrate", "max");
            // What is read ahead of a stream, and kept behind it for a quick step back. Local files are read as they play.
            SetOption("demuxer-max-bytes", "32MiB");
            SetOption("demuxer-max-back-bytes", "8MiB");
            SetOption("user-agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) RiseMediaPlayer/1.0");
            SetOption("ytdl", "yes");
            SetOption("volume-max", MaxVolumeCeiling.ToString(CultureInfo.InvariantCulture));
            // The WinUI subtitle overlay is the only renderer, so mpv's own subtitle drawing stays off from the start.
            SetOption("sub-visibility", PlayerSettings.SubtitleStyle.MpvVisibility);
            ApplyStreamOptions();
            var device = PlayerSettingsStore.Instance.LoadAudioDevice();
            if (device.Length > 0) SetOption("audio-device", device);
            // Keep the audio device open between files and pre-open the next playlist entry,
            // so a same-format track change does not drop the output. Unsupported options are ignored.
            MpvNative.mpv_set_option_string(player, "gapless-audio", "yes");
            MpvNative.mpv_set_option_string(player, "prefetch-playlist", "yes");
            // Smaller audio output buffer, so the device has less queued audio to drain at a track change.
            MpvNative.mpv_set_option_string(player, "audio-buffer", "0.05");
            var streamProtocolError = CdStreamProtocol.Register(player);
            if (streamProtocolError < 0)
                RenderDiagnostics.Write($"audio cd stream protocol registration failed: {MpvNative.ErrorMessage(streamProtocolError)}");
            Check(MpvNative.mpv_initialize(player), "initialize libmpv");
            foreach (var script in MpvPluginStore.ListPlugins())
            {
                try { MpvNative.Command(player, "load-script", script); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Failed to load mpv plugin '{script}': {ex.Message}"); }
            }
            lock (renderGate)
            {
                rendersOnGpu = gpuDevice != null && MpvNative.CreateD3D11RenderContext(player, gpuDevice.Device.NativePointer, out renderContext) >= 0;
                if (rendersOnGpu)
                {
                    gpuFramebuffer = Marshal.AllocHGlobal(IntPtr.Size);
                    gpuNoTimingWait = Marshal.AllocHGlobal(sizeof(int));
                    Marshal.WriteInt32(gpuNoTimingWait, 0);
                    gpuRenderParameters = new[]
                    {
                        new MpvNative.RenderParam(22, gpuFramebuffer),
                        new MpvNative.RenderParam(12, gpuNoTimingWait),
                        new MpvNative.RenderParam(0, IntPtr.Zero)
                    };
                }
                else
                {
                    gpuDevice?.Dispose();
                    gpuDevice = null;
                    Check(MpvNative.CreateRenderContext(player, out renderContext), "create software render context");
                }
                RenderDiagnostics.Write($"render context created gpu={rendersOnGpu}");
            }
            ApplyEffectiveVolume();
            eventThread = new Thread(EventLoop) { IsBackground = true, Name = "Rise libmpv events" };
            eventThread.Start();
            RendererCreated?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            lock (renderGate)
            {
                if (renderContext != IntPtr.Zero)
                {
                    MpvNative.mpv_render_context_free(renderContext);
                    renderContext = IntPtr.Zero;
                }
            }
            MpvNative.mpv_terminate_destroy(player);
            player = IntPtr.Zero;
            throw;
        }
    }

    public void ExecuteCommand(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        lock (gate)
        {
            EnsureAdvancedPlayer();
            Check(MpvNative.mpv_command_string(player, command), "execute mpv command");
        }
    }

    public string ReadProperty(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (gate)
        {
            EnsureAdvancedPlayer();
            var error = MpvNative.mpv_get_property(player, name, 1, out var data);
            // Property unavailable (e.g. sub-text with no cue showing) is a normal state, not a failure.
            if (error == MpvPropertyUnavailable) return string.Empty;
            Check(error, $"read mpv property '{name}'");
            try { return MpvNative.Utf8(data); }
            finally { MpvNative.mpv_free(data); }
        }
    }

    public void WriteProperty(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        lock (gate)
        {
            EnsureAdvancedPlayer();
            Check(MpvNative.mpv_set_property_string(player, name, value), $"set mpv property '{name}'");
        }
    }

    // audio-device-list is a node list; the string form of mpv_get_property_string returns it as JSON.
    public IReadOnlyList<AudioDeviceInfo> GetAudioDevices()
    {
        lock (gate)
        {
            EnsureAdvancedPlayer();
            return ParseAudioDevices(MpvNative.GetProperty(player, "audio-device-list"));
        }
    }

    private static List<AudioDeviceInfo> ParseAudioDevices(string json)
    {
        var devices = new List<AudioDeviceInfo>();
        if (json.Length == 0) return devices;
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var description = item.TryGetProperty("description", out var d) ? d.GetString() ?? name : name;
            if (name.Length > 0) devices.Add(new AudioDeviceInfo(name, description));
        }
        return devices;
    }

    public PlaybackRequirement GetAvailableFeatures()
    {
        lock (gate)
        {
            if (disposed || midi != null || player == IntPtr.Zero) return PlaybackRequirement.None;
            var audio = 0;
            var video = 0;
            var subtitles = 0;
            var count = (int)GetDouble("track-list/count");
            for (var index = 0; index < count; index++)
            {
                var prefix = $"track-list/{index}/";
                switch (MpvNative.GetProperty(player, prefix + "type"))
                {
                    case "audio": audio++; break;
                    case "video" when !IsTrue(MpvNative.GetProperty(player, prefix + "albumart")): video++; break;
                    case "sub": subtitles++; break;
                }
            }
            var features = PlaybackRequirement.None;
            if (audio > 0) features |= PlaybackRequirement.Audio;
            if (video > 0) features |= PlaybackRequirement.Video;
            if (subtitles > 0) features |= PlaybackRequirement.Subtitles;
            if (audio > 1) features |= PlaybackRequirement.MultipleAudio;
            if (video > 1) features |= PlaybackRequirement.MultipleVideo;
            if (subtitles > 1) features |= PlaybackRequirement.MultipleSubtitles;
            if (GetDouble("chapter-list/count") > 0) features |= PlaybackRequirement.Chapters;
            if (IsTrue(MpvNative.GetProperty(player, "seekable"))) features |= PlaybackRequirement.Seekable;
            return features;
        }
    }

    public IReadOnlyList<PlaybackTrack> GetTracks()
    {
        lock (gate)
        {
            if (disposed || midi != null || player == IntPtr.Zero) return Array.Empty<PlaybackTrack>();
            var tracks = new List<PlaybackTrack>();
            var count = (int)GetDouble("track-list/count");
            for (var index = 0; index < count; index++)
            {
                var prefix = $"track-list/{index}/";
                var type = MpvNative.GetProperty(player, prefix + "type") switch
                {
                    "audio" => PlaybackTrackType.Audio,
                    "sub" => PlaybackTrackType.Subtitle,
                    "video" when !IsTrue(MpvNative.GetProperty(player, prefix + "albumart")) => PlaybackTrackType.Video,
                    _ => (PlaybackTrackType?)null
                };
                if (type == null || !int.TryParse(MpvNative.GetProperty(player, prefix + "id"),
                    NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)) continue;
                var w = (int)GetDouble(prefix + "demux-w");
                var h = (int)GetDouble(prefix + "demux-h");
                var bitrate = (long)GetDouble(prefix + "demux-bitrate");
                var selected = IsTrue(MpvNative.GetProperty(player, prefix + "selected"));
                // mpv marks both subtitle tracks as selected; main-selection 1 is the secondary one.
                var secondary = type == PlaybackTrackType.Subtitle && selected
                    && GetDouble(prefix + "main-selection") == 1;
                tracks.Add(new PlaybackTrack(type.Value, id, MpvNative.GetProperty(player, prefix + "title"),
                    ValidLanguageTag(MpvNative.GetProperty(player, prefix + "lang")), MpvNative.GetProperty(player, prefix + "codec"),
                    selected && !secondary, w, h, bitrate, secondary));
            }
            return tracks;
        }
    }

    // Media files and streams can carry malformed language tags (YouTube audio does), which .NET culture APIs reject.
    private static string ValidLanguageTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return string.Empty;
        try
        {
            _ = System.Globalization.CultureInfo.GetCultureInfo(tag.Trim());
            return tag.Trim();
        }
        catch (System.Globalization.CultureNotFoundException)
        {
            return string.Empty;
        }
    }

    private void EnsureAdvancedPlayer()
    {
        ThrowIfDisposed();
        if (midi != null) throw new NotSupportedException("mpv advanced controls are unavailable for Windows MIDI playback.");
        EnsurePlayer();
    }

    private void SetOption(string name, string value) =>
        Check(MpvNative.mpv_set_option_string(player, name, value), $"set mpv option '{name}'");

    private void ApplyStreamOptions()
    {
        var (screenWidth, screenHeight) = DisplayMetrics.DesktopSize();
        var format = StreamQualityRules.FormatSelector(PlayerSettingsStore.Instance.LoadStreamQuality(), screenWidth, screenHeight);
        if (format.Length > 0) SetOption("ytdl-format", format);
        SetOption("ytdl-raw-options", YtdlRawOptions(PlayerSettingsStore.Instance.LoadBrowserCookies()));
    }

    // One list, so the cookies setting adds to the base options instead of replacing them. yt-dlp
    // keeps its player cache between runs, which saves a download and a challenge solve per track.
    private static string YtdlRawOptions(bool browserCookies)
    {
        var options = new List<string> { "no-config=", "no-playlist=" };
        options.Add(YtDlp.CacheDirectory is { } cache ? $"cache-dir=[{cache}]" : "no-cache-dir=");
        if (browserCookies) options.Add("cookies-from-browser=edge");
        return string.Join(',', options);
    }

    private void SetLavfiGraph(AudioVisualisation visualisation)
    {
        var graph = visualisation != AudioVisualisation.AlbumArt
            ? "[aid1]asplit=2[audio][viz];[audio]anull[ao];[viz]showfreqs=s=80x64:r=60:mode=bar:fscale=log:ascale=sqrt:colors=white,format=bgr0[vo]"
            : "";
        Check(MpvNative.mpv_set_property_string(player, "lavfi-complex", graph), "configure audio visualization");
    }

    private string ReadTracks()
    {
        if (!long.TryParse(MpvNative.GetProperty(player, "track-list/count"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var count) || count <= 0)
            return "mpv audio/video tracks";

        var result = new StringBuilder();
        for (long index = 0; index < count; index++)
        {
            var prefix = $"track-list/{index}/";
            var type = MpvNative.GetProperty(player, prefix + "type");
            var codec = MpvNative.GetProperty(player, prefix + "codec");
            if (type.Length == 0) continue;
            if (result.Length > 0) result.Append(Environment.NewLine);
            result.Append(type);
            if (codec.Length > 0) result.Append(": ").Append(codec);
        }
        return result.Length == 0 ? "mpv audio/video tracks" : result.ToString();
    }

    private void EventLoop()
    {
        var handle = player;
        while (!stopping)
        {
            var eventPointer = MpvNative.mpv_wait_event(handle, 0.2);
            if (eventPointer == IntPtr.Zero) continue;
            var current = Marshal.PtrToStructure<MpvNative.Event>(eventPointer);
            if (current.Id == EventShutdown) break;
            if (current.Id == EventFileLoaded || current.Id == EventVideoReconfig)
            {
                lock (gate)
                {
                    if (disposed) return;
                    UpdateRenderSize();
                    if (current.Id == EventFileLoaded)
                    {
                        suppressCompleted = false;
                        if (awaitingSwapLoad)
                        {
                            awaitingSwapLoad = false;
                            overlapFinishing = true;
                            StartFade(0, 1, OverlapFinishMs);
                            // Cleared before the advance is announced: the player answers it with the next song,
                            // which must still be there when the fade ends.
                            nextPath = "";
                            RaiseTrackAdvanced(currentPath);
                        }
                        loadCompletion?.TrySetResult(true);
                        ConfirmGaplessAdvance();
                        QueueGaplessNext();
                    }
                }
            }
            else if (current.Id == EventEndFile)
            {
                var ended = Marshal.PtrToStructure<MpvNative.EndFileEvent>(current.Data);
                if (ended.Reason == EndReasonEof && TryBeginGaplessAdvance()) { }
                else if (ended.Reason == EndReasonEof) RaiseCompleted();
                else if (ended.Reason == EndReasonError)
                {
                    var message = $"Unable to play '{MediaSource.DisplayName(currentPath)}': {MpvNative.ErrorMessage(ended.Error)}";
                    AppLog.Append("streaming.log", $"mpv EventEndFile error: {message}");
                    bool loading;
                    lock (gate)
                    {
                        loading = loadCompletion is { Task.IsCompleted: false };
                        loadCompletion?.TrySetException(new InvalidOperationException(message));
                    }
                    // While an open waits, it reports the failure (and may retry); otherwise playback failed mid-track.
                    if (!loading) RaiseFailed(message);
                }
            }
        }
    }

    // At EOF mpv moves to the appended entry, but its index may not be updated yet, so the
    // advance is confirmed by the next file-loaded event instead. A short timer falls back to Completed.
    private bool TryBeginGaplessAdvance()
    {
        lock (gate)
        {
            if (disposed || string.IsNullOrEmpty(queuedPath)) return false;
            gaplessEofPending = true;
            gaplessFallbackTimer?.Dispose();
            gaplessFallbackTimer = new Timer(_ => GaplessFallback(), null, GaplessFallbackMs, Timeout.Infinite);
            return true;
        }
    }

    private void ConfirmGaplessAdvance()
    {
        if (!gaplessEofPending) return;
        gaplessEofPending = false;
        gaplessFallbackTimer?.Dispose();
        gaplessFallbackTimer = null;
        var incoming = queuedPath;
        queuedPath = "";
        currentPath = incoming;
        nextPath = "";
        suppressCompleted = false;
        RaiseTrackAdvanced(incoming);
    }

    private void GaplessFallback()
    {
        bool fallback;
        lock (gate)
        {
            fallback = gaplessEofPending && !disposed;
            gaplessEofPending = false;
            queuedPath = "";
            gaplessFallbackTimer?.Dispose();
            gaplessFallbackTimer = null;
        }
        if (fallback) RaiseCompleted();
    }

    private void ClearGapless()
    {
        queuedPath = "";
        queuedPending = false;
        gaplessEofPending = false;
        gaplessFallbackTimer?.Dispose();
        gaplessFallbackTimer = null;
    }

    private void CheckMidiCompletion(object? state)
    {
        try
        {
            lock (gate)
            {
                if (disposed || midi == null || midiCompletionRaised) return;
                var playback = midi.GetState();
                if (playback.IsPlaying)
                {
                    midiWasPlaying = true;
                    return;
                }
                var tolerance = Math.Min(1500, Math.Max(100, playback.Duration / 10));
                if (midiWasPlaying && playback.Duration > 0 && playback.Position >= playback.Duration - tolerance)
                {
                    midiCompletionRaised = true;
                    RaiseCompleted();
                }
            }
        }
        catch (Exception ex) { RaiseFailed($"MIDI playback status failed: {ex.Message}"); }
    }

    public PlaybackState GetState()
    {
        lock (gate)
        {
            if (midi != null) return midi.GetState();
            if (player == IntPtr.Zero || disposed) return default;
            var position = ToMilliseconds(GetDouble("time-pos"));
            var duration = Math.Max(parsedDuration, ToMilliseconds(GetDouble("duration")));
            MaybeStartFadeOut(position, duration);
            return new(!IsTrue(MpvNative.GetProperty(player, "pause"))
                    && !IsTrue(MpvNative.GetProperty(player, "idle-active")),
                IsTrue(MpvNative.GetProperty(player, "seekable")), position, duration);
        }
    }

    public Task TogglePauseAsync() => Task.Run(() =>
    {
        lock (gate)
        {
            ThrowIfDisposed();
            if (midi != null) { midi.TogglePause(); return; }
            CancelOverlap();
            EnsurePlayer();
            if (IsTrue(MpvNative.GetProperty(player, "idle-active")) && currentPath.Length > 0)
            {
                Check(MpvNative.Command(player, "loadfile", ToMpvUrl(currentPath), "replace"), "restart media");
                Check(MpvNative.mpv_set_property_string(player, "pause", "no"), "resume playback");
                return;
            }
            var paused = IsTrue(MpvNative.GetProperty(player, "pause"));
            Check(MpvNative.mpv_set_property_string(player, "pause", paused ? "no" : "yes"), "toggle pause");
        }
    });

    public Task StopAsync() => Task.Run(() =>
    {
        lock (gate)
        {
            ThrowIfDisposed();
            if (midi != null) { midi.Stop(); return; }
            CancelOverlap();
            if (player != IntPtr.Zero) Check(MpvNative.Command(player, "stop"), "stop playback");
        }
    });

    public void Seek(long milliseconds)
    {
        lock (gate)
        {
            ThrowIfDisposed();
            if (midi != null) { midi.Seek(milliseconds); return; }
            if (player != IntPtr.Zero && IsTrue(MpvNative.GetProperty(player, "seekable")))
                SetDouble("time-pos", Math.Max(0, milliseconds) / 1000d);
        }
    }

    private void StopCurrent()
    {
        ClearGapless();
        midiCompletionTimer?.Dispose();
        midiCompletionTimer = null;
        midi?.Dispose();
        midi = null;
        midiCompletionRaised = false;
        midiWasPlaying = false;
        StopFade();
        DestroyOverlap();
        fadeGain = 1;
        fadeOutStarted = false;
        if (player != IntPtr.Zero)
        {
            Check(MpvNative.Command(player, "stop"), "stop current media");
            loadCompletion = null;
        }
        parsedDuration = 0;
    }

    private void SetDouble(string property, double value) =>
        Check(MpvNative.mpv_set_property_string(player, property, value.ToString("R", CultureInfo.InvariantCulture)), $"set {property}");

    private double GetDouble(string property) => GetDouble(player, property);

    private static double GetDouble(IntPtr handle, string property) =>
        double.TryParse(MpvNative.GetProperty(handle, property), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 0;

    private static long ToMilliseconds(double seconds) =>
        seconds <= 0 ? 0 : (long)Math.Min(long.MaxValue, seconds * 1000d);

    private static bool IsTrue(string value) => value.Equals("yes", StringComparison.OrdinalIgnoreCase)
        || value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";

    // Maps an app-level audio CD track URI to the custom mpv stream URI used to load it.
    private static string ToMpvUrl(string path) =>
        DiscHelper.TryParseAudioCdUri(path, out var device, out var trackNumber) && trackNumber is not null
            ? CdStreamProtocol.BuildUri(device, trackNumber.Value)
            : path;

    private static bool IsVideoPath(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".3g2" or ".3gp" or ".asf" or ".avi" or ".avchd" or ".divx" or ".dv" or ".flv" or
        ".h261" or ".h263" or ".h264" or ".m1v" or ".m2t" or ".m2ts" or ".m2v" or ".m4v" or
        ".mjpeg" or ".mjpg" or ".mkv" or ".mov" or ".mp4" or ".mpeg" or ".mpg" or ".mts" or
        ".mxf" or ".ogm" or ".ogv" or ".qt" or ".rm" or ".rmvb" or ".ts" or ".vob" or ".webm" or ".wmv";

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var value in values)
            if (!string.IsNullOrWhiteSpace(value)) return value;
        return "";
    }

    private void Check(int error, string operation)
    {
        if (error >= 0) return;
        throw new InvalidOperationException($"Unable to {operation}: {MpvNative.ErrorMessage(error)} (mpv error {error}).");
    }

    private void RaiseFailed(string message)
    {
        try { Failed?.Invoke(this, message); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private void RaiseCompleted()
    {
        if (suppressCompleted) return;
        try { Completed?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    public void Dispose()
    {
        Thread? worker;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            stopping = true;
            loadCompletion?.TrySetException(new ObjectDisposedException(nameof(MpvPlaybackService)));
            StopFade();
            DestroyOverlap();
            midiCompletionTimer?.Dispose();
            midiCompletionTimer = null;
            midi?.Dispose();
            midi = null;
            lock (renderGate)
            {
                if (renderContext != IntPtr.Zero)
                {
                    MpvNative.mpv_render_context_free(renderContext);
                    renderContext = IntPtr.Zero;
                }
            }
            worker = eventThread;
        }
        worker?.Join();
        lock (gate)
        {
            if (player != IntPtr.Zero)
            {
                MpvNative.mpv_terminate_destroy(player);
                player = IntPtr.Zero;
            }
            gpuDevice?.Dispose();
            gpuDevice = null;
            if (gpuFramebuffer != IntPtr.Zero) Marshal.FreeHGlobal(gpuFramebuffer);
            if (gpuNoTimingWait != IntPtr.Zero) Marshal.FreeHGlobal(gpuNoTimingWait);
            gpuFramebuffer = IntPtr.Zero;
            gpuNoTimingWait = IntPtr.Zero;
        }
    }
}
