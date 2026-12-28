using System;
using System.Globalization;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.Storage;

namespace Rise.App.Player;

/// <summary>
/// Plays local media, discs and network streams. The player itself is shared with the macOS and Linux apps
/// (<see cref="RisePlayer"/>); this adds what is particular to Windows: the Direct3D picture, artwork,
/// and looking up a stream's address.
/// </summary>
public class MpvPlaybackService : IPlaybackService, IPlaybackWarmUp, IVisualisationPlaybackService, IPlaybackCompletionSource, IAdvancedPlaybackService, IPlaybackTrackService, ICrossfadePlayback, ISmartVolumePlayback
{
    private const string DefaultTracks = "mpv audio/video tracks";

    private readonly IStreamingService streaming;
    // Held for short changes only. Events come without it, and nothing waits for a file to open while holding it.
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
    // Only made for the first thing it plays (see RendererCreated).
    private RisePlayer? player;
    private IntPtr renderContext;
    private GpuRenderDevice? gpuDevice;
    private volatile bool rendersOnGpu;
    private IntPtr gpuFramebuffer;
    private IntPtr gpuNoTimingWait;
    private MpvNative.RenderParam[]? gpuRenderParameters;
    private bool sphericalShaderActive;
    private VideoFitMode fitMode;
    // The view has turned since the last frame was drawn.
    private volatile bool viewTurned;
    // Set by mpv when there is a frame to draw, so that nothing has to keep asking.
    private readonly AutoResetEvent frameReady = new(false);
    private GCHandle frameReadyHandle;
    private volatile bool disposed;
    private int volume = 100;
    private int volumeBoostPercent;
    private int crossfadeSeconds;
    private bool smartVolume;
    // Covers are kept whole, at up to several megabytes each: those of the songs around the one that is playing.
    private const int MostCovers = 4;
    private readonly ConcurrentDictionary<string, EmbeddedArtwork.Result> artworkCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<string> coverOrder = new();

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

    public bool CanSetVolume => true;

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
                var wanted = Math.Clamp(value, 0, 100 + volumeBoostPercent);
                // Set again with every song. The player keeps it, and asking it costs a wait.
                if (wanted == volume) return;
                volume = wanted;
                player?.SetVolume(volume);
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
        set
        {
            lock (gate)
            {
                crossfadeSeconds = Math.Clamp(value, 0, PlayerSettingsStore.Instance.MaxCrossfadeSeconds);
                if (!disposed) player?.SetCrossfade(crossfadeSeconds);
            }
        }
    }

    /// <summary>
    /// Plays every local song at about the same loudness. A song's own ReplayGain tags are used when it has them;
    /// otherwise it is measured once. Either way mpv plays it at one fixed gain, so the song itself is not altered.
    /// </summary>
    public bool SmartVolume
    {
        get { lock (gate) return smartVolume; }
        set
        {
            lock (gate)
            {
                smartVolume = value;
                if (!disposed) player?.SetSmartVolume(value);
            }
        }
    }

    // Sets the extra gain above 100% (0-100, step 25).
    public int VolumeBoostPercent
    {
        get { lock (gate) return volumeBoostPercent; }
        set
        {
            lock (gate)
            {
                var wanted = Math.Clamp(value, 0, 100);
                if (wanted == volumeBoostPercent) return;
                volumeBoostPercent = wanted;
                volume = Math.Clamp(volume, 0, 100 + volumeBoostPercent);
                if (!disposed) player?.SetVolumeBoost(volumeBoostPercent);
            }
        }
    }

    public void SetNextPath(string? path)
    {
        PreloadTrack(path);
        var next = string.IsNullOrEmpty(path) ? null : path;
        var direct = next is not null && MediaSource.IsYouTubeMusic(next) ? streaming.CachedDirectAudio(next) : null;
        var opened = Volatile.Read(ref openRequest);
        var change = Interlocked.Increment(ref nextChange);
        _ = Task.Run(() =>
        {
            try
            {
                lock (gate)
                {
                    // Another song was opened, or another put next, before this had its turn.
                    if (disposed || opened != Volatile.Read(ref openRequest) || change != Volatile.Read(ref nextChange)) return;
                    player?.SetNext(next, ToRise(direct));
                }
            }
            catch (RiseCoreException ex) { Debug.WriteLine(ex); }
        });
    }

    private int nextChange;

    private static RiseDirectStream? ToRise(DirectStream? direct) => direct is null ? null : new(direct.Url, direct.UserAgent);

    public void PreloadTrack(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (MediaSource.IsStream(path))
        {
            _ = streaming.PreparePlaybackAsync(path);
            return;
        }
        if (MediaSource.IsDisc(path) || IsVideoPath(path) || artworkCache.ContainsKey(path))
            return;

        _ = Task.Run(() =>
        {
            try
            {
                if (!File.Exists(path)) return;
                if (!artworkCache.TryAdd(path, EmbeddedArtwork.Read(path))) return;
                coverOrder.Enqueue(path);
                while (artworkCache.Count > MostCovers && coverOrder.TryDequeue(out var oldest)) artworkCache.TryRemove(oldest, out _);
            }
            catch { /* Preload is best-effort. */ }
        });
    }

    // Builds MediaProperties for the track the player already has loaded, without reopening it.
    public MediaProperties CurrentProperties(string path)
    {
        RiseMetadata known;
        lock (gate)
        {
            ThrowIfDisposed();
            known = EnsurePlayer().Metadata;
        }
        var tracks = TracksText(known);
        if (AudioCdRegistry.TryGetTrack(path, out var cd))
        {
            return new MediaProperties(path, cd.Title, cd.Artist, cd.Album, 0, tracks)
            {
                IsVideo = false,
                IsStream = false,
                AlbumArt = cd.Artwork,
            };
        }
        if (streaming.Find(path) is { } remote)
        {
            return new MediaProperties(path, remote.Title, remote.Artist, remote.Album, 0, tracks)
            {
                IsVideo = false,
                IsStream = true,
                AlbumArt = streaming.GetCachedArtwork(path),
            };
        }
        var stream = MediaSource.IsStream(path) || MediaSource.IsDisc(path);
        var file = stream ? null : new FileInfo(path);
        var title = FirstNonEmpty(known.Title, known.MediaTitle, MediaSource.DisplayName(path));
        var artwork = stream ? new EmbeddedArtwork.Result(null, null, "") : artworkCache.TryGetValue(path, out var ready) ? ready : EmbeddedArtwork.Read(path);
        return new MediaProperties(path, title, known.Artist, known.Album, file is { Exists: true } ? file.Length : 0, tracks)
        {
            IsVideo = false,
            IsStream = stream,
            AlbumArt = artwork.Data,
            ArtworkError = artwork.Error
        };
    }

    private static string TracksText(RiseMetadata known) =>
        known.Tracks.Length == 0 ? DefaultTracks : string.Join(Environment.NewLine, known.Tracks);

    // Comes on the player's own thread.
    private void OnPlayerEvent(RisePlayerEvent happened)
    {
        switch (happened.Event)
        {
            case RisePlayerEventKind.Completed:
                RaiseCompleted();
                break;
            case RisePlayerEventKind.Advanced:
                // Not here: this is the thread that mpv is heard on.
                _ = Task.Run(ReadState);
                RaiseTrackAdvanced(happened.Path);
                break;
            case RisePlayerEventKind.Failed:
                var message = CannotPlay(happened.Path, happened.Message);
                AppLog.Append("streaming.log", $"playback broke off: {message}");
                RaiseFailed(message);
                break;
            case RisePlayerEventKind.VideoSize:
                RaiseVideoSizeChanged((happened.Width, happened.Height));
                var scale = Math.Min(1d, Math.Min(1920d / happened.Width, 1080d / happened.Height));
                renderWidth = Math.Max(1, (int)Math.Round(happened.Width * scale));
                renderHeight = Math.Max(1, (int)Math.Round(happened.Height * scale));
                break;
        }
    }

    private static string CannotPlay(string path, string reason) => $"Unable to play '{MediaSource.DisplayName(path)}': {reason}";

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
    /// The renderer exists. It takes tens of megabytes, so it is only there while something with a picture is open: a
    /// video, or the spectrum a visualiser draws from. Comes on any thread, and handlers must not wait for another one.
    /// </summary>
    internal event EventHandler? RendererCreated;

    /// <summary>The renderer is gone, and what was made with its device can go too. Comes as <see cref="RendererCreated"/> does.</summary>
    internal event EventHandler? RendererReleased;

    /// <summary>Waits until there may be a frame to draw, or for a moment.</summary>
    internal void WaitForFrame() => frameReady.WaitOne(250);

    /// <summary>Has the frame drawn again, because where it is drawn to has changed.</summary>
    internal void WakeRenderer() => frameReady.Set();

    internal bool HasRenderer
    {
        get
        {
            lock (renderGate) return !disposed && renderContext != IntPtr.Zero;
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

    /// <summary>Takes a frame from mpv without drawing it.</summary>
    internal void SkipFrame()
    {
        lock (renderGate)
        {
            if (renderContext == IntPtr.Zero || (MpvNative.mpv_render_context_update(renderContext) & 1) == 0) return;
            unsafe
            {
                var skip = 1;
                _ = MpvNative.mpv_render_context_render(renderContext, [new(13, (IntPtr)(&skip)), new(0, IntPtr.Zero)]);
            }
            // The frame that was drawn last is an old one by now.
            viewTurned = true;
        }
    }

    // Renders the current frame into a Direct3D 11 texture. Returns false when mpv has no new frame and force is not set.
    // Nor when the texture was made with the device of an earlier renderer.
    internal bool RenderToTexture(GpuRenderDevice device, IntPtr texture, bool force)
    {
        lock (renderGate)
        {
            if (!rendersOnGpu || device != gpuDevice || renderContext == IntPtr.Zero || gpuRenderParameters == null) return false;
            // The core waits for update() to be called, so it is always called, even when a redraw is forced.
            var updated = (MpvNative.mpv_render_context_update(renderContext) & 1) != 0;
            var turned = viewTurned;
            viewTurned = false;
            if (!updated && !force && !turned) return false;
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
            fitMode = mode;
            if (!rendersOnGpu || disposed || player == null) return;
            player.Set("panscan", mode == VideoFitMode.Fill ? "1" : "0");
            // The shader for 360° videos draws the view for the space there is, so it gets all of it.
            player.Set("keepaspect", mode == VideoFitMode.Stretch || sphericalShaderActive ? "no" : "yes");
        }
    }

    private static string SphericalShaderPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders", "mpv360.glsl");

    private int? chosenLines;

    // Someone who chose a quality for one video means the next ones too, until the app is closed.
    private RiseQualityLimit QualityLimit
    {
        get
        {
            if (chosenLines is { } lines) return new(lines, false);
            var (width, height) = DisplayMetrics.DesktopSize();
            var quality = PlayerSettingsStore.Instance.StreamQuality;
            return new(PlaybackPlan.LineLimit(quality, width, height), quality == "auto");
        }
    }

    /// <summary>Whether the quality is left to the app.</summary>
    internal bool IsQualityAutomatic => chosenLines is null;

    /// <summary>What the open online video offers. Null for anything else.</summary>
    internal RiseOnline? Online
    {
        get { lock (gate) return disposed ? null : player?.Online; }
    }

    internal static SphereLayout? LayoutOf(RiseOnline? online) =>
        Enum.TryParse<SphereLayout>(online?.Layout, ignoreCase: true, out var layout) ? layout : null;

    /// <summary>Plays the open online video in another quality. Null leaves the choice to the app.</summary>
    internal void ChooseQuality(RiseQuality? quality)
    {
        lock (gate)
        {
            if (disposed || player is null) return;
            chosenLines = quality?.Lines;
            player.ChooseQuality(quality?.Track, QualityLimit);
        }
    }

    /// <summary>Whether a video can be looked around in, which takes a graphics card.</summary>
    internal bool CanLookAround => rendersOnGpu;

    /// <summary>Shows a 360° video as seen from its middle. Null shows the picture as it is.</summary>
    internal void SetSphericalView(SphericalView? view)
    {
        lock (gate)
        {
            if (disposed || player == null) return;
            var wanted = view is not null && rendersOnGpu;
            if (wanted)
            {
                player.Command("change-list", "glsl-shader-opts", "add", view!.ToMpvShaderOptions());
                // mpv itself draws only as often as the video has frames, which is too few to turn smoothly.
                viewTurned = true;
                frameReady.Set();
            }
            if (wanted == sphericalShaderActive) return;
            player.Command("change-list", "glsl-shaders", wanted ? "append" : "remove", SphericalShaderPath);
            sphericalShaderActive = wanted;
            ApplyVideoFit(fitMode);
        }
    }

    internal void GetRenderSize(out int width, out int height)
    {
        width = renderWidth;
        height = renderHeight;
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
        CancelLoad(request);
        try
        {
            // Stream resolution runs before the open gate, so it overlaps the previous track's
            // load and a newer open cancels it instead of waiting behind it.
            var source = MediaSource.IsStream(path) ? await PrepareStreamAsync(path, cancellation.Token).ConfigureAwait(false) : null;
            return await Task.Run(() => Open(path, source, request, visualisation, position, paused)).ConfigureAwait(false);
        }
        finally
        {
            if (Interlocked.CompareExchange(ref openCancellation, null, cancellation) == cancellation) cancellation.Dispose();
        }
    }

    private bool IsNewest(int request) => request == Volatile.Read(ref openRequest);

    // Makes an older open that still waits for its file give up, unless a newer one than this has come already.
    private void CancelLoad(int request)
    {
        lock (gate)
            if (!disposed && IsNewest(request)) player?.CancelLoad();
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
        if (resolved.Failure is { } failure)
        {
            var reason = StreamingService.Describe(failure, path);
            AppLog.Append("streaming.log", $"{path} cannot be opened: {reason}");
            throw new InvalidOperationException(reason);
        }
        return new PreparedStream(resolved.MediaUrl, resolved.RefererUrl, null);
    }

    private MediaProperties Open(string path, PreparedStream? source, int request, AudioVisualisation visualisation, long position, bool paused)
    {
        // An open that had not begun to load when it was cancelled is cancelled again.
        while (!openGate.Wait(100)) CancelLoad(request);
        try
        {
            // A newer open arrived while this one waited: leave the player to it.
            if (!IsNewest(request)) throw new OperationCanceledException("Playback load was superseded.");
            var opened = OpenCore(path, source, visualisation, position, paused);
            ReadState();
            return opened;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lock (gate)
            {
                if (!disposed) player?.Stop();
            }
            throw;
        }
        finally { openGate.Release(); }
    }

    private MediaProperties OpenCore(string path, PreparedStream? source, AudioVisualisation visualisation, long position, bool paused)
    {
        var stream = MediaSource.IsStream(path);
        var file = stream || MediaSource.IsDisc(path) ? null : new FileInfo(path);
        if (file is { Exists: false }) throw new FileNotFoundException("The media file no longer exists.", path);

        var displayName = MediaSource.DisplayName(file?.FullName ?? path);
        RenderDiagnostics.Write($"open begin {displayName}");
        var direct = source?.Direct;
        var item = PlaybackPlan.ItemOf(file?.FullName ?? path);
        var request = Describe(file?.FullName ?? path, item, source) with
        {
            Spectrum = visualisation != AudioVisualisation.AlbumArt,
            PositionMs = position,
            Paused = paused,
            Quality = QualityLimit,
        };
        var kind = request.Kind;
        AudioCdTrackMetadata? cdMetadata = null;
        if (kind == RiseMediaKind.AudioCd) AudioCdRegistry.TryGetTrack(request.Path, out cdMetadata);
        var isVideo = item.IsVideo;
        // Embedded artwork is read while mpv opens the file, unless it was read ahead of time.
        EmbeddedArtwork.Result? cachedArtwork = null;
        Task<EmbeddedArtwork.Result>? artworkTask = null;
        if (kind == RiseMediaKind.File && !isVideo)
        {
            if (artworkCache.TryGetValue(request.Path, out var hit)) cachedArtwork = hit;
            else artworkTask = Task.Run(() => EmbeddedArtwork.Read(request.Path));
        }

        var sphere = isVideo && file is not null ? SphericalView.LayoutOf(file.FullName) : null;
        RisePlayer engine;
        lock (gate)
        {
            ThrowIfDisposed();
            engine = EnsurePlayer();
            RenderVisualisation = isVideo || kind == RiseMediaKind.Stream ? AudioVisualisation.AlbumArt : visualisation;
            // A stream has to be opened to know whether it has a picture.
            if (isVideo || kind == RiseMediaKind.Stream || visualisation != AudioVisualisation.AlbumArt) EnsureRenderer(engine);
            else ReleaseRenderer();
            // Before the first frame, so it never shows flat.
            SetSphericalView(sphere is { } layout ? SphericalView.Front(layout) : null);
        }

        RiseLoaded loaded;
        try
        {
            loaded = Load(engine, request, displayName);
        }
        catch (InvalidOperationException) when (direct is not null)
        {
            streaming.ForgetDirectAudio(path);
            throw;
        }
        // An extracted stream can be refused (an expired or client-bound signature). The watch URL was opened instead then.
        if (loaded.DirectProblem is { } problem)
        {
            AppLog.Append("streaming.log", $"Direct stream failed for {displayName} ({problem}); opened through yt-dlp.");
            streaming.ForgetDirectAudio(path);
        }
        if (stream)
            AppLog.Append("streaming.log", $"mpv file loaded for {displayName}{(direct is null || loaded.DirectProblem is not null ? "" : " (direct stream)")}");
        RenderDiagnostics.Write("file loaded");
        if (stream && loaded.Features.Video > 0 && LayoutOf(Online) is { } told)
        {
            sphere = told;
            lock (gate) SetSphericalView(SphericalView.Front(told));
        }

        var artwork = kind == RiseMediaKind.AudioCd
            ? new EmbeddedArtwork.Result(false, cdMetadata?.Artwork, "")
            : cachedArtwork ?? artworkTask?.GetAwaiter().GetResult() ?? new EmbeddedArtwork.Result(null, null, "");
        if (kind == RiseMediaKind.File && artwork.IsVideo == true) isVideo = true;
        if (kind == RiseMediaKind.Stream)
        {
            isVideo = loaded.Features.Video > 0;
            if (!isVideo)
            {
                RenderVisualisation = visualisation;
                if (visualisation == AudioVisualisation.AlbumArt)
                    lock (gate) ReleaseRenderer();
            }
        }
        var known = loaded.Metadata;
        return new MediaProperties(request.Path,
            cdMetadata?.Title ?? FirstNonEmpty(known.Title, stream ? "" : known.MediaTitle, displayName),
            cdMetadata?.Artist ?? known.Artist, cdMetadata?.Album ?? known.Album, file?.Length ?? 0, TracksText(known))
        {
            IsVideo = isVideo,
            IsStream = stream,
            SphereLayout = isVideo ? sphere : null,
            AlbumArt = isVideo ? null : artwork.Data,
            ArtworkError = artwork.Error
        };
    }

    // What mpv opens for an item.
    private static RiseLoadRequest Describe(string path, MediaItem item, PreparedStream? source)
    {
        var request = new RiseLoadRequest(item.Path) { Kind = item.Kind, Device = item.Device };
        // Preferred languages let mpv pick matching tracks on load. Empty leaves mpv's own choice in place.
        var (audio, subtitles) = PlayerSettingsStore.Instance.PreferredTrackLanguages;
        switch (item.Kind)
        {
            // A YouTube Music track keeps its watch URL as its identity; the direct URL only plays it.
            case RiseMediaKind.Music:
                return request with { Direct = ToRise(source?.Direct) };
            case RiseMediaKind.Stream when source is not null:
                return request with { Path = source.MediaUrl, Referrer = source.Referer ?? "" };
            case RiseMediaKind.Disc:
                return request with
                {
                    // The disc is known by what was opened, and mpv opens it by a short address.
                    Path = path,
                    Url = item.Path,
                    DiscMenu = PlayerSettingsStore.Instance.Choice(SettingKey.PlayerDiscStart) == "Menu",
                    AudioLanguages = audio,
                    SubtitleLanguages = subtitles,
                };
            case RiseMediaKind.File:
                return request with { AudioLanguages = audio, SubtitleLanguages = subtitles };
            default:
                return request;
        }
    }

    private static RiseLoaded Load(RisePlayer engine, RiseLoadRequest request, string displayName)
    {
        try
        {
            return engine.Load(request);
        }
        catch (RiseCoreException ex)
        {
            throw new InvalidOperationException($"Unable to play '{displayName}': {ex.Message}", ex);
        }
        catch (TimeoutException ex)
        {
            AppLog.Append("streaming.log", $"timed out opening {displayName}");
            throw new TimeoutException($"mpv did not finish loading '{displayName}' in time.", ex);
        }
    }

    // Render directly to a D3D11 SwapChainPanel on a dedicated background render thread, falling back to CPU if unavailable.
    private const bool GpuRenderingEnabled = true;

    internal bool RendersOnGpu => rendersOnGpu;
    internal GpuRenderDevice? GpuDevice => gpuDevice;

    private RisePlayer EnsurePlayer()
    {
        if (player != null) return player;
        var created = new RisePlayer(MpvNative.RuntimePath, new RisePlayerSettings
        {
            Options = PlayerOptions(),
            LoudnessLog = Path.Combine(ApplicationData.Current.LocalFolder.Path, "loudness.txt"),
            Volume = volume,
            VolumeBoost = volumeBoostPercent,
            CrossfadeSeconds = crossfadeSeconds,
            SmartVolume = smartVolume,
        }, OnPlayerEvent);
        try
        {
            foreach (var script in MpvPluginStore.ListPlugins())
            {
                try { created.Command("load-script", script); }
                catch (RiseCoreException ex) { Debug.WriteLine($"Failed to load mpv plugin '{script}': {ex.Message}"); }
            }
        }
        catch
        {
            created.Dispose();
            throw;
        }
        player = created;
        return created;
    }

    // Held under the gate, as is ReleaseRenderer.
    private void EnsureRenderer(RisePlayer engine)
    {
        if (renderContext != IntPtr.Zero) return;
        gpuDevice = GpuRenderingEnabled ? GpuRenderDevice.TryCreate() : null;
        try
        {
            CreateRenderer(engine.MpvHandle);
            ChooseDecoder(engine);
        }
        catch
        {
            FreeRenderer();
            throw;
        }
        RendererCreated?.Invoke(this, EventArgs.Empty);
    }

    private void ChooseDecoder(RisePlayer engine) =>
        engine.Set("hwdec", rendersOnGpu && PlayerSettingsStore.Instance.IsOn(SettingKey.PlayerVideoHardware) ? "auto-copy" : "no");

    private void OnSettingChanged(string key)
    {
        if (key != SettingKey.PlayerVideoHardware) return;
        lock (gate)
            if (!disposed && player is { } engine && renderContext != IntPtr.Zero) ChooseDecoder(engine);
    }

    private void ReleaseRenderer()
    {
        if (renderContext == IntPtr.Zero) return;
        FreeRenderer();
        RendererReleased?.Invoke(this, EventArgs.Empty);
    }

    private Dictionary<string, string> PlayerOptions()
    {
        var settings = PlayerSettingsStore.Instance;
        var (screenWidth, screenHeight) = DisplayMetrics.DesktopSize();
        var ytDlp = StreamingShell.Client.YtDlp;
        var options = PlaybackPlan.MpvOptions(new MpvChoices
        {
            UserAgent = ytDlp.UserAgent,
            CacheFolder = ytDlp.CacheFolder,
            CookiesFrom = settings.BrowserCookies ? "edge" : null,
            Quality = settings.StreamQuality,
            ScreenWidth = screenWidth,
            ScreenHeight = screenHeight,
            AudioDevice = settings.AudioDevice,
        });
        options["gpu-api"] = "d3d11";
        if (settings.IsOn(SettingKey.PlayerSpeedKeep))
            options["speed"] = (settings.Number(SettingKey.PlayerSpeedPercent) / 100.0).ToString("0.##", CultureInfo.InvariantCulture);
        return options;
    }

    private void CreateRenderer(IntPtr handle)
    {
        lock (renderGate)
        {
            rendersOnGpu = gpuDevice != null && MpvNative.CreateD3D11RenderContext(handle, gpuDevice.Device.NativePointer, out renderContext) >= 0;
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
                var error = MpvNative.CreateRenderContext(handle, out renderContext);
                if (error < 0)
                    throw new InvalidOperationException($"Unable to create software render context: {MpvNative.ErrorMessage(error)} (mpv error {error}).");
            }
            frameReadyHandle = GCHandle.Alloc(frameReady);
            unsafe { MpvNative.mpv_render_context_set_update_callback(renderContext, &OnFrameReady, GCHandle.ToIntPtr(frameReadyHandle)); }
            RenderDiagnostics.Write($"render context created gpu={rendersOnGpu}");
        }
    }

    private void FreeRenderer()
    {
        lock (renderGate)
        {
            if (renderContext != IntPtr.Zero)
            {
                // Closes the video, if one is still open. The callback is not called any more once this returns.
                MpvNative.mpv_render_context_free(renderContext);
                renderContext = IntPtr.Zero;
            }
            if (frameReadyHandle.IsAllocated) frameReadyHandle.Free();
            if (gpuFramebuffer != IntPtr.Zero) Marshal.FreeHGlobal(gpuFramebuffer);
            if (gpuNoTimingWait != IntPtr.Zero) Marshal.FreeHGlobal(gpuNoTimingWait);
            gpuFramebuffer = gpuNoTimingWait = IntPtr.Zero;
            gpuRenderParameters = null;
            rendersOnGpu = false;
            gpuDevice?.Dispose();
            gpuDevice = null;
        }
    }

    // Comes on a thread of mpv's, which must not be called back from here.
    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnFrameReady(IntPtr data) => ((AutoResetEvent)GCHandle.FromIntPtr(data).Target!).Set();

    public void ExecuteCommand(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        lock (gate) Advanced($"run '{command}'", engine => engine.CommandLine(command));
    }

    // A property that is unavailable (e.g. sub-text with no cue showing) reads as empty, which is not a failure.
    public string ReadProperty(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var value = "";
        lock (gate) Advanced($"read mpv property '{name}'", engine => value = engine.Get(name));
        return value;
    }

    public IReadOnlyList<ChapterItem> GetChapters(double durationMs)
    {
        RiseChapter[] chapters = [];
        lock (gate) Advanced("list chapters", engine => chapters = engine.Chapters(durationMs));
        return Array.ConvertAll(chapters, chapter => new ChapterItem(chapter.Title, chapter.TimeMs, chapter.EndMs, chapter.IsIntro));
    }

    public void WriteProperty(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        lock (gate) Advanced($"set mpv property '{name}'", engine => engine.Set(name, value));
    }

    private void Advanced(string operation, Action<RisePlayer> action)
    {
        ThrowIfDisposed();
        try { action(EnsurePlayer()); }
        catch (RiseCoreException ex) { throw new InvalidOperationException($"Unable to {operation}: {ex.Message}", ex); }
    }

    public IReadOnlyList<AudioDeviceInfo> GetAudioDevices()
    {
        RiseAudioDevice[] devices = [];
        lock (gate) Advanced("list audio devices", engine => devices = engine.AudioDevices);
        return devices.Select(device => new AudioDeviceInfo(device.Name, device.Description)).ToArray();
    }

    public PlaybackRequirement GetAvailableFeatures()
    {
        lock (gate)
        {
            if (disposed || player == null) return PlaybackRequirement.None;
            var known = player.Features;
            var features = PlaybackRequirement.None;
            if (known.Audio > 0) features |= PlaybackRequirement.Audio;
            if (known.Video > 0) features |= PlaybackRequirement.Video;
            if (known.Subtitles > 0) features |= PlaybackRequirement.Subtitles;
            if (known.Audio > 1) features |= PlaybackRequirement.MultipleAudio;
            if (known.Video > 1) features |= PlaybackRequirement.MultipleVideo;
            if (known.Subtitles > 1) features |= PlaybackRequirement.MultipleSubtitles;
            if (known.Chapters > 0) features |= PlaybackRequirement.Chapters;
            if (known.Seekable) features |= PlaybackRequirement.Seekable;
            return features;
        }
    }

    /// <summary>The DVD or Blu-ray that is open. Null when something else is.</summary>
    internal RiseDisc? Disc
    {
        get { lock (gate) return disposed ? null : player?.Disc; }
    }

    /// <summary>Does something with the disc that is open.</summary>
    internal void WithDisc(Action<RisePlayer> action)
    {
        lock (gate)
            if (!disposed && player is not null) action(player);
    }

    public IReadOnlyList<PlaybackTrack> GetTracks()
    {
        lock (gate)
        {
            if (disposed || player == null) return Array.Empty<PlaybackTrack>();
            return player.Tracks.Select(track => new PlaybackTrack(
                track.Kind switch
                {
                    RiseTrackKind.Audio => PlaybackTrackType.Audio,
                    RiseTrackKind.Subtitle => PlaybackTrackType.Subtitle,
                    _ => PlaybackTrackType.Video,
                },
                track.Id, track.Title, ValidLanguageTag(track.Language), track.Codec, track.Selected,
                track.Width, track.Height, track.Bitrate, track.Secondary, track.IsPicture)).ToArray();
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

    // One list, so the cookies setting adds to the base options instead of replacing them. yt-dlp
    // keeps its player cache between runs, which saves a download and a challenge solve per track.
    // mpv answers between its other work, and the app asks from the thread that draws. So what is known is kept here, that
    // thread is given it at once, and it is read again in the background.
    private readonly object stateGate = new();
    private PlaybackState known;
    private double knownRate;
    private long knownAt;
    // Goes up with every seek, so that a state read before one does not take its place.
    private int seeks;
    private (long Position, int Opened)? seekTo;
    private bool isSeeking;
    private bool isReadingState;

    public PlaybackState GetState()
    {
        PlaybackState state;
        lock (stateGate)
        {
            state = StateNow();
            if (isReadingState || isSeeking) return state;
            isReadingState = true;
        }
        _ = Task.Run(() =>
        {
            ReadState();
            lock (stateGate) isReadingState = false;
        });
        return state;
    }

    // Under stateGate. It has played on since it was read.
    private PlaybackState StateNow()
    {
        if (!known.IsPlaying || isSeeking) return known;
        var position = known.Position + (long)(Stopwatch.GetElapsedTime(knownAt).TotalMilliseconds * knownRate);
        return known with { Position = known.Duration > 0 ? Math.Min(position, Math.Max(known.Position, known.Duration)) : position };
    }

    // Waits for mpv, so never on the interface thread.
    private void ReadState()
    {
        int seeksBefore;
        lock (stateGate) seeksBefore = seeks;
        PlaybackState read = default;
        var rate = 0d;
        try
        {
            lock (gate)
            {
                if (player is { } engine && !disposed)
                {
                    var state = engine.State;
                    read = new(state.Playing, state.Seekable, state.PositionMs, state.DurationMs);
                    // It stands still while a stream has to wait for more.
                    if (state.Playing && !MpvValues.IsEnabled(engine.Get("core-idle")))
                        rate = MpvValues.ParsePositive(engine.Get("speed"));
                }
            }
        }
        catch (RiseCoreException ex)
        {
            Debug.WriteLine(ex);
            return;
        }
        lock (stateGate)
        {
            if (seeks != seeksBefore) return;
            (known, knownRate, knownAt) = (read, rate, Stopwatch.GetTimestamp());
        }
    }

    public Task TogglePauseAsync() => Task.Run(() =>
    {
        lock (gate)
        {
            ThrowIfDisposed();
            EnsurePlayer().TogglePause();
        }
        ReadState();
    });

    public Task StopAsync() => Task.Run(() =>
    {
        lock (gate)
        {
            ThrowIfDisposed();
            player?.Stop();
        }
        ReadState();
    });

    // Shown there at once. While the seek bar is dragged, only the latest place is gone to.
    public void Seek(long milliseconds)
    {
        ThrowIfDisposed();
        var opened = Volatile.Read(ref openRequest);
        lock (stateGate)
        {
            (known, knownAt) = (known with { Position = Math.Max(0, milliseconds) }, Stopwatch.GetTimestamp());
            seeks++;
            seekTo = (milliseconds, opened);
            if (isSeeking) return;
            isSeeking = true;
        }
        _ = Task.Run(FollowSeeks);
    }

    private void FollowSeeks()
    {
        while (true)
        {
            (long Position, int Opened) to;
            lock (stateGate)
            {
                if (seekTo is not { } next)
                {
                    isSeeking = false;
                    break;
                }
                (to, seekTo) = (next, null);
            }
            try
            {
                lock (gate)
                    // It was meant for what was open then.
                    if (!disposed && to.Opened == Volatile.Read(ref openRequest)) player?.Seek(to.Position);
            }
            catch (RiseCoreException ex) { Debug.WriteLine(ex); }
        }
        ReadState();
    }

    private static bool IsVideoPath(string path) => RiseMedia.Formats.Picture.Contains(Path.GetExtension(path));

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var value in values)
            if (!string.IsNullOrWhiteSpace(value)) return value;
        return "";
    }

    private void RaiseFailed(string message)
    {
        try { Failed?.Invoke(this, message); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private void RaiseCompleted()
    {
        try { Completed?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
        }
        // Without the lock: this waits for the player's own thread, which may be telling a listener something.
        FreeRenderer();
        player?.Dispose();
    }
}
