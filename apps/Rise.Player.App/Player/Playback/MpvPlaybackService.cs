using System;
using System.Globalization;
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
public class MpvPlaybackService : IPlaybackService, IPlaybackWarmUp, IPlaybackCompletionSource, IAdvancedPlaybackService, IPlaybackTrackService, ICrossfadePlayback, ISmartVolumePlayback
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
    // Only made for the first thing it plays (see RendererCreated).
    private volatile RisePlayer? player;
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
        if (disposed) return;
        // It does not wait for mpv. Nor for the gate, as this is the thread that draws.
        try { player?.SetNext(next, ToRise(direct)); }
        catch (Exception ex) when (ex is RiseCoreException or ObjectDisposedException) { Debug.WriteLine(ex); }
    }

    private static RiseDirectStream? ToRise(DirectStream? direct) => direct is null ? null : new(direct.Url, direct.UserAgent);

    public void PreloadTrack(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        if (MediaSource.IsStream(path))
        {
            _ = streaming.PreparePlaybackAsync(path);
            return;
        }
        if (disposed) return;
        try { player?.PreloadCover(path); }
        catch (Exception ex) when (ex is RiseCoreException or ObjectDisposedException) { Debug.WriteLine(ex); }
    }

    // Builds MediaProperties for the track the player already has loaded, without reopening it.
    public MediaProperties CurrentProperties(string path)
    {
        RisePlayer engine;
        lock (gate)
        {
            ThrowIfDisposed();
            engine = EnsurePlayer();
        }
        var known = engine.Metadata;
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
        return new MediaProperties(path, title, known.Artist, known.Album, file is { Exists: true } ? file.Length : 0, tracks)
        {
            IsVideo = false,
            IsStream = stream,
            AlbumArt = engine.Cover(path),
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
    /// The renderer exists. It takes tens of megabytes, so it is only there while a video is open. Comes on any thread, and
    /// handlers must not wait for another one.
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

    public Task<MediaProperties> OpenAsync(string path) => OpenAsync(path, 0);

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

    public async Task<MediaProperties> OpenAsync(string path, long position, bool paused = false)
    {
        if (!MediaSource.IsSupported(path) || MediaSource.PlaysInService(path)) throw new NotSupportedException("Unsupported media source.");
        if (MediaSource.IsStream(path)) path = MediaSource.ValidateStream(path);
        var request = Interlocked.Increment(ref openRequest);
        var cancellation = new CancellationTokenSource();
        Interlocked.Exchange(ref openCancellation, cancellation)?.Cancel();
        BeginOpen(request);
        try
        {
            // Stream resolution runs before the open gate, so it overlaps the previous track's
            // load and a newer open cancels it instead of waiting behind it.
            var source = MediaSource.IsStream(path) ? await PrepareStreamAsync(path, cancellation.Token).ConfigureAwait(false) : null;
            return await Task.Run(() => Open(path, source, request, position, paused)).ConfigureAwait(false);
        }
        finally
        {
            if (Interlocked.CompareExchange(ref openCancellation, null, cancellation) == cancellation) cancellation.Dispose();
        }
    }

    private bool IsNewest(int request) => request == Volatile.Read(ref openRequest);

    private void BeginOpen(int request)
    {
        lock (gate)
            if (!disposed && IsNewest(request)) player?.BeginOpen();
    }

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

    private MediaProperties Open(string path, PreparedStream? source, int request, long position, bool paused)
    {
        // An open that had not begun to load when it was cancelled is cancelled again.
        while (!openGate.Wait(100)) CancelLoad(request);
        try
        {
            // A newer open arrived while this one waited: leave the player to it.
            if (!IsNewest(request)) throw new OperationCanceledException("Playback load was superseded.");
            return OpenCore(path, source, position, paused);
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

    private MediaProperties OpenCore(string path, PreparedStream? source, long position, bool paused)
    {
        var stream = MediaSource.IsStream(path);
        var file = stream || MediaSource.IsDisc(path) ? null : new FileInfo(path);
        if (file is { Exists: false }) throw new FileNotFoundException("The media file no longer exists.", path);

        var displayName = MediaSource.DisplayName(file?.FullName ?? path);
        RenderDiagnostics.Write($"open begin {displayName}");
        var direct = source?.Direct;
        var item = PlaybackPlan.ItemOf(file?.FullName ?? path);
        // Preferred languages let mpv pick matching tracks on load. Empty leaves mpv's own choice in place.
        var (audio, subtitles) = PlayerSettingsStore.Instance.PreferredTrackLanguages;
        var request = new RiseLoadRequest(file?.FullName ?? path)
        {
            Found = source is null ? null : new(source.MediaUrl, source.Referer),
            Direct = ToRise(direct),
            DiscMenu = PlayerSettingsStore.Instance.Choice(SettingKey.PlayerDiscStart) == "Menu",
            AudioLanguages = audio,
            SubtitleLanguages = subtitles,
            PositionMs = position,
            Paused = paused,
            Quality = QualityLimit,
        };
        var kind = item.Kind;
        AudioCdTrackMetadata? cdMetadata = null;
        if (kind == RiseMediaKind.AudioCd) AudioCdRegistry.TryGetTrack(item.Path, out cdMetadata);
        var isVideo = item.IsVideo;
        var sphere = isVideo && file is not null ? SphericalView.LayoutOf(file.FullName) : null;
        RisePlayer engine;
        lock (gate)
        {
            ThrowIfDisposed();
            engine = EnsurePlayer();
            // A stream has to be opened to know whether it has a picture.
            if (isVideo || kind == RiseMediaKind.Stream) EnsureRenderer(engine);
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

        isVideo = loaded.IsVideo;
        if (kind == RiseMediaKind.Stream && !isVideo)
            lock (gate) ReleaseRenderer();
        var known = loaded.Metadata;
        return new MediaProperties(loaded.Path,
            cdMetadata?.Title ?? loaded.Title,
            cdMetadata?.Artist ?? known.Artist, cdMetadata?.Album ?? known.Album, file?.Length ?? 0, TracksText(known))
        {
            IsVideo = isVideo,
            IsStream = stream,
            SphereLayout = isVideo ? sphere : null,
            AlbumArt = isVideo ? null : kind == RiseMediaKind.AudioCd ? cdMetadata?.Artwork : engine.Cover(loaded.Path),
        };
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

    public RiseReadings GetReadings(bool isVideo)
    {
        RiseReadings? readings = null;
        lock (gate) Advanced("read what is playing", engine => readings = engine.Readings(isVideo));
        return readings!;
    }

    public double GetVideoAspect()
    {
        var aspect = 0.0;
        lock (gate) Advanced("read the shape of the picture", engine => aspect = engine.VideoAspect);
        return aspect;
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
    // It never waits for mpv, so it can be asked from the thread that draws. Not under the gate: that may be held for longer.
    public PlaybackState GetState()
    {
        if (disposed || player is not { } engine) return default;
        try
        {
            var state = engine.State;
            return new(state.Playing, state.Seekable, state.PositionMs, state.DurationMs);
        }
        catch (Exception ex) when (ex is RiseCoreException or ObjectDisposedException)
        {
            Debug.WriteLine(ex);
            return default;
        }
    }

    public Task TogglePauseAsync() => Task.Run(() =>
    {
        lock (gate)
        {
            ThrowIfDisposed();
            EnsurePlayer().TogglePause();
        }
    });

    public Task StopAsync() => Task.Run(() =>
    {
        lock (gate)
        {
            ThrowIfDisposed();
            player?.Stop();
        }
    });

    // Shown there at once. While the seek bar is dragged, only the latest place is gone to.
    public void Seek(long milliseconds)
    {
        ThrowIfDisposed();
        try { player?.Seek(milliseconds); }
        catch (Exception ex) when (ex is RiseCoreException or ObjectDisposedException) { Debug.WriteLine(ex); }
    }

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
