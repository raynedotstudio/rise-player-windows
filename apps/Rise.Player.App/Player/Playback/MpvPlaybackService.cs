using System;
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
/// (<see cref="RisePlayer"/>); this adds what is particular to Windows: the Direct3D picture, MIDI, audio CDs, artwork,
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
    private MidiPlayer? midi;
    private Timer? midiCompletionTimer;
    private volatile bool disposed;
    private bool midiCompletionRaised;
    private bool midiWasPlaying;
    private int volume = 100;
    private int volumeBoostPercent;
    private int crossfadeSeconds;
    private bool smartVolume;
    private readonly ConcurrentDictionary<string, EmbeddedArtwork.Result> artworkCache = new(StringComparer.OrdinalIgnoreCase);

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
                volume = Math.Clamp(value, 0, 100 + volumeBoostPercent);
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
                crossfadeSeconds = Math.Clamp(value, 0, PlayerSettings.MaxCrossfadeSeconds);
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
                volumeBoostPercent = Math.Clamp(value, 0, 100);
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
        lock (gate)
            if (!disposed) player?.SetNext(next, ToRise(direct));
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
        var artwork = stream ? new EmbeddedArtwork.Result(null, null, "") : EmbeddedArtwork.Read(path);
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
    /// mpv and its renderer exist. They take about 30 MB, so they are only made for the first thing mpv plays, which may
    /// be never for someone who streams. Comes on any thread, and handlers must not wait for another one.
    /// </summary>
    internal event EventHandler? RendererCreated;

    internal bool HasRenderer
    {
        get
        {
            lock (gate) return !disposed && player != null;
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
            if (!rendersOnGpu || disposed || player == null) return;
            player.Set("panscan", mode == VideoFitMode.Fill ? "1" : "0");
            player.Set("keepaspect", mode == VideoFitMode.Stretch ? "no" : "yes");
        }
    }

    private static string SphericalShaderPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders", "mpv360.glsl");

    internal void SetSphericalView(bool enabled, SphericalView view)
    {
        lock (gate)
        {
            if (disposed || player == null) return;
            var wanted = enabled && rendersOnGpu;
            if (wanted != sphericalShaderActive)
                player.Command("change-list", "glsl-shaders", wanted ? "append" : "remove", SphericalShaderPath);
            sphericalShaderActive = wanted;
            if (wanted) player.Command("change-list", "glsl-shader-opts", "add", view.ToMpvShaderOptions());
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
            return OpenCore(path, source, visualisation, position, paused);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            lock (gate)
            {
                if (!disposed)
                {
                    CloseMidi();
                    player?.Stop();
                }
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
        if (MediaSource.IsMidi(path)) return OpenMidi(file!);

        var displayName = MediaSource.DisplayName(file?.FullName ?? path);
        RenderDiagnostics.Write($"open begin {displayName}");
        var direct = source?.Direct;
        var request = Describe(file?.FullName ?? path, source) with
        {
            Spectrum = visualisation != AudioVisualisation.AlbumArt,
            PositionMs = position,
            Paused = paused,
        };
        var kind = request.Kind;
        AudioCdTrackMetadata? cdMetadata = null;
        if (kind == RiseMediaKind.AudioCd) AudioCdRegistry.TryGetTrack(request.Path, out cdMetadata);
        var isVideo = kind == RiseMediaKind.Disc || kind == RiseMediaKind.File && IsVideoPath(request.Path);
        // Embedded artwork is read while mpv opens the file, unless it was read ahead of time.
        EmbeddedArtwork.Result? cachedArtwork = null;
        Task<EmbeddedArtwork.Result>? artworkTask = null;
        if (kind == RiseMediaKind.File && !isVideo)
        {
            if (artworkCache.TryGetValue(request.Path, out var hit)) cachedArtwork = hit;
            else artworkTask = Task.Run(() => EmbeddedArtwork.Read(request.Path));
        }

        RisePlayer engine;
        lock (gate)
        {
            ThrowIfDisposed();
            CloseMidi();
            engine = EnsurePlayer();
            RenderVisualisation = isVideo || kind == RiseMediaKind.Stream ? AudioVisualisation.AlbumArt : visualisation;
        }

        RiseLoaded loaded;
        try
        {
            loaded = Load(engine, request, displayName);
        }
        catch (InvalidOperationException ex) when (direct is not null)
        {
            // An extracted stream can be refused (an expired or client-bound signature). Drop it and
            // let mpv's own yt-dlp hook open the watch URL instead.
            AppLog.Append("streaming.log", $"Direct stream failed for {displayName} ({ex.Message}); retrying through yt-dlp.");
            streaming.ForgetDirectAudio(path);
            loaded = Load(engine, request with { Direct = null }, displayName);
        }
        if (stream) AppLog.Append("streaming.log", $"mpv file loaded for {displayName}{(direct is null ? "" : " (direct stream)")}");
        RenderDiagnostics.Write("file loaded");

        var artwork = kind == RiseMediaKind.AudioCd
            ? new EmbeddedArtwork.Result(false, cdMetadata?.Artwork, "")
            : cachedArtwork ?? artworkTask?.GetAwaiter().GetResult() ?? new EmbeddedArtwork.Result(null, null, "");
        if (kind == RiseMediaKind.File && artwork.IsVideo == true) isVideo = true;
        if (kind == RiseMediaKind.Stream)
        {
            isVideo = loaded.Features.Video > 0;
            if (!isVideo) RenderVisualisation = visualisation;
        }
        var known = loaded.Metadata;
        return new MediaProperties(request.Path,
            cdMetadata?.Title ?? FirstNonEmpty(known.Title, stream ? "" : known.MediaTitle, displayName),
            cdMetadata?.Artist ?? known.Artist, cdMetadata?.Album ?? known.Album, file?.Length ?? 0, TracksText(known))
        {
            IsVideo = isVideo,
            IsStream = stream,
            IsSpherical = isVideo && file != null && SphericalVideoDetector.IsSpherical(file.FullName),
            AlbumArt = isVideo ? null : artwork.Data,
            ArtworkError = artwork.Error
        };
    }

    // What kind of thing a path is, and what mpv opens for it.
    private static RiseLoadRequest Describe(string path, PreparedStream? source)
    {
        if (source is not null)
        {
            // A YouTube Music track keeps its watch URL as its identity; the direct URL only plays it.
            return MediaSource.IsYouTubeMusic(path)
                ? new RiseLoadRequest(path) { Kind = RiseMediaKind.Music, Direct = ToRise(source.Direct) }
                : new RiseLoadRequest(source.MediaUrl) { Kind = RiseMediaKind.Stream, Referrer = source.Referer ?? "" };
        }
        if (DiscHelper.IsAudioCdUri(path))
        {
            if (!DiscHelper.TryParseAudioCdUri(path, out var drive, out var trackNumber) || trackNumber is null)
                throw new InvalidOperationException("Audio CD track URI is missing its track number.");
            return new RiseLoadRequest(path) { Kind = RiseMediaKind.AudioCd, Url = CdStreamProtocol.BuildUri(drive, trackNumber.Value) };
        }
        if (MediaSource.IsDisc(path))
        {
            var (url, device, _) = DiscAddress.Read(path);
            return new RiseLoadRequest(url) { Kind = RiseMediaKind.Disc, Device = string.IsNullOrEmpty(device) ? null : device };
        }
        if (Path.GetExtension(path).Equals(".iso", StringComparison.OrdinalIgnoreCase))
            return new RiseLoadRequest("dvd://") { Kind = RiseMediaKind.Disc, Device = path };

        // Preferred languages let mpv pick matching tracks on load. Empty leaves mpv's own choice in place.
        var (audio, subtitles) = PlayerSettingsStore.Instance.LoadPreferredTrackLanguages();
        return new RiseLoadRequest(path) { AudioLanguages = audio, SubtitleLanguages = subtitles };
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
        gpuDevice ??= GpuRenderingEnabled ? GpuRenderDevice.TryCreate() : null;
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
            var streamProtocolError = CdStreamProtocol.Register(created.MpvHandle);
            if (streamProtocolError < 0)
                RenderDiagnostics.Write($"audio cd stream protocol registration failed: {MpvNative.ErrorMessage(streamProtocolError)}");
            foreach (var script in MpvPluginStore.ListPlugins())
            {
                try { created.Command("load-script", script); }
                catch (RiseCoreException ex) { Debug.WriteLine($"Failed to load mpv plugin '{script}': {ex.Message}"); }
            }
            CreateRenderer(created.MpvHandle);
        }
        catch
        {
            FreeRenderer();
            created.Dispose();
            throw;
        }
        player = created;
        RendererCreated?.Invoke(this, EventArgs.Empty);
        return created;
    }

    private Dictionary<string, string> PlayerOptions()
    {
        var settings = PlayerSettingsStore.Instance;
        var (screenWidth, screenHeight) = DisplayMetrics.DesktopSize();
        var options = new Dictionary<string, string>
        {
            ["user-agent"] = StreamingShell.Client.YtDlp.UserAgent,
            // The WinUI subtitle overlay is the only renderer, so mpv's own subtitle drawing stays off from the start.
            ["sub-visibility"] = SubtitleStyle.MpvVisibility,
            ["ytdl-raw-options"] = YtdlRawOptions(settings.LoadBrowserCookies()),
        };
        if (gpuDevice != null)
        {
            options["hwdec"] = "auto-copy";
            options["gpu-api"] = "d3d11";
        }
        var format = StreamQualityRules.FormatSelector(settings.LoadStreamQuality(), screenWidth, screenHeight);
        if (format.Length > 0) options["ytdl-format"] = format;
        var device = settings.LoadAudioDevice();
        if (device.Length > 0) options["audio-device"] = device;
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
            RenderDiagnostics.Write($"render context created gpu={rendersOnGpu}");
        }
    }

    private void FreeRenderer()
    {
        lock (renderGate)
        {
            if (renderContext == IntPtr.Zero) return;
            MpvNative.mpv_render_context_free(renderContext);
            renderContext = IntPtr.Zero;
        }
    }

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
        if (midi != null) throw new NotSupportedException("mpv advanced controls are unavailable for Windows MIDI playback.");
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
            if (disposed || midi != null || player == null) return PlaybackRequirement.None;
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

    public IReadOnlyList<PlaybackTrack> GetTracks()
    {
        lock (gate)
        {
            if (disposed || midi != null || player == null) return Array.Empty<PlaybackTrack>();
            return player.Tracks.Select(track => new PlaybackTrack(
                track.Kind switch
                {
                    RiseTrackKind.Audio => PlaybackTrackType.Audio,
                    RiseTrackKind.Subtitle => PlaybackTrackType.Subtitle,
                    _ => PlaybackTrackType.Video,
                },
                track.Id, track.Title, ValidLanguageTag(track.Language), track.Codec, track.Selected,
                track.Width, track.Height, track.Bitrate, track.Secondary)).ToArray();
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
    private static string YtdlRawOptions(bool browserCookies)
    {
        var options = new List<string> { "no-config=", "no-playlist=" };
        options.Add(StreamingShell.Client.YtDlp.CacheFolder is { } cache ? $"cache-dir=[{cache}]" : "no-cache-dir=");
        if (browserCookies) options.Add("cookies-from-browser=edge");
        return string.Join(',', options);
    }

    private MediaProperties OpenMidi(FileInfo file)
    {
        lock (gate)
        {
            ThrowIfDisposed();
            CloseMidi();
            player?.Stop();
            midi = new MidiPlayer();
            midi.Open(file.FullName);
            midiCompletionRaised = false;
            midiWasPlaying = true;
            midiCompletionTimer = new Timer(CheckMidiCompletion, null, 200, 200);
            return new MediaProperties(file.FullName, MediaSource.DisplayName(file.FullName), "", "", file.Length, "MIDI (Windows sequencer)");
        }
    }

    private void CloseMidi()
    {
        midiCompletionTimer?.Dispose();
        midiCompletionTimer = null;
        midi?.Dispose();
        midi = null;
        midiCompletionRaised = false;
        midiWasPlaying = false;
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
            if (player == null || disposed) return default;
            var state = player.State;
            return new(state.Playing, state.Seekable, state.PositionMs, state.DurationMs);
        }
    }

    public Task TogglePauseAsync() => Task.Run(() =>
    {
        lock (gate)
        {
            ThrowIfDisposed();
            if (midi != null) midi.TogglePause();
            else EnsurePlayer().TogglePause();
        }
    });

    public Task StopAsync() => Task.Run(() =>
    {
        lock (gate)
        {
            ThrowIfDisposed();
            if (midi != null) midi.Stop();
            else player?.Stop();
        }
    });

    public void Seek(long milliseconds)
    {
        lock (gate)
        {
            ThrowIfDisposed();
            if (midi != null) midi.Seek(milliseconds);
            else player?.Seek(milliseconds);
        }
    }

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
            CloseMidi();
        }
        // Without the lock: this waits for the player's own thread, which may be telling a listener something.
        FreeRenderer();
        player?.Dispose();
        gpuDevice?.Dispose();
        gpuDevice = null;
        if (gpuFramebuffer != IntPtr.Zero) Marshal.FreeHGlobal(gpuFramebuffer);
        if (gpuNoTimingWait != IntPtr.Zero) Marshal.FreeHGlobal(gpuNoTimingWait);
        gpuFramebuffer = IntPtr.Zero;
        gpuNoTimingWait = IntPtr.Zero;
    }
}
