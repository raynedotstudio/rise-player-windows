using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;
using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.System;
using Rise.App.Player.Extensions;
using Rise.App.Player.Hub;
using Rise.App.Player.Playlists;
using Rise.App.Player.Services;
using Rise.Library;
using Rise.Library.Native;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;

using System.Threading;
using System.Threading.Tasks;

namespace Rise.App.Player;

public sealed record VideoSize(int Width, int Height);

public sealed partial class PlayerViewModel : ObservableObject, IDisposable, IContentHubHost
{
    private int seekBackSeconds = PlayerSettings.DefaultSeekBackSeconds;
    private int seekForwardSeconds = PlayerSettings.DefaultSeekForwardSeconds;

    public int SeekBackSeconds
    {
        get => seekBackSeconds;
        set
        {
            var normalized = PlayerSettings.NormalizeSeekSeconds(value, PlayerSettings.DefaultSeekBackSeconds);
            if (!SetProperty(ref seekBackSeconds, normalized)) return;
            if (!restoringSettings) PlayerSettingsStore.Instance.SeekBackSeconds = normalized;
        }
    }

    public int SeekForwardSeconds
    {
        get => seekForwardSeconds;
        set
        {
            var normalized = PlayerSettings.NormalizeSeekSeconds(value, PlayerSettings.DefaultSeekForwardSeconds);
            if (!SetProperty(ref seekForwardSeconds, normalized)) return;
            if (!restoringSettings) PlayerSettingsStore.Instance.SeekForwardSeconds = normalized;
        }
    }
    // mpv plays files, discs and streams; Apple Music songs are played in full by Apple's own player.
    private readonly IPlaybackService mediaPlayback;
    // The streaming services' own players (Apple Music, Spotify), each playing only its own items.
    private readonly IReadOnlyList<IStreamingPlayback> streamingPlayback;
    // The engine playing the current item, switched by UsePlaybackForAsync.
    private IPlaybackService playback;
    private readonly IAnimatedArtworkSource animatedArtworkSource;
    // The album whose animated art is shown or being found, so a metadata refresh does not restart it.
    private string animatedArtworkKey = "";
    private CancellationTokenSource? animatedArtworkCts;
    private readonly IStreamingService streaming;
    private readonly IFilePicker picker;
    private readonly IClipboardImage clipboardImage;
    private readonly IFolderPicker folderPicker;
    private readonly IUiDispatcher dispatcher;
    private readonly PlaybackQueue queue = new();
    private CancellationTokenSource? collectionResolutionCts;
    private int currentOpenVersion;
    private long lastSlowRefresh;
    private long lastEqualiserPoll;
    private bool slowMetadataInitialized;
    private readonly SnapshotService snapshots;
    public ObservableCollection<QueueItem> QueueItems { get; } = new();
    public ObservableCollection<QueueItem> QueueAlbumItems { get; } = new();
    private int folderScanVersion;
    public int LastNavigationDirection { get; private set; } = 1;
    private bool disposed;
    private bool isPickingFolder;
    private long lastEqualiserRevision;
    private bool chaptersLoaded;
    [ObservableProperty] public partial double[] ChapterPositions { get; set; } = Array.Empty<double>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChapters))]
    public partial IReadOnlyList<ChapterItem> Chapters { get; set; } = Array.Empty<ChapterItem>();

    public bool HasChapters => Chapters.Count > 0;

    public event EventHandler? StreamRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ControlsVisibilityChanged;
    public void NotifyControlsVisibilityChanged() => ControlsVisibilityChanged?.Invoke(this, EventArgs.Empty);

    // Raised once per opened video with its native (rotation-corrected) pixel size, for auto resize.
    public event EventHandler<VideoSize>? VideoSizeReady;
    public event EventHandler? FullScreenRequested;
    public event EventHandler? AdvancedConsoleRequested;
    public event EventHandler? VisualisationChanging;
    public event EventHandler? VisualisationChanged;
    public event EventHandler? PlaybackEnded;

    public void ApplyCrossfadeSettings()
    {
        if (mediaPlayback is MpvPlaybackService mpvService)
            mpvService.CrossfadeSeconds = PlayerSettingsStore.Instance.LoadCrossfadeEnabled() ? PlayerSettingsStore.Instance.LoadCrossfadeSeconds() : 0;
    }

    // Starts libmpv (and the streaming services' players, when signed in) in the background so the first open does not wait for them.
    public void WarmPlayback()
    {
        foreach (var engine in Engines)
            if (engine is IPlaybackWarmUp warmUp) warmUp.WarmUp();
    }

    // Loads every installed extension off the UI thread, then refreshes bindings on the UI thread.
    // Completes once the extensions are loaded, so a launch request can rely on them.
    public Task LoadExtensionsInBackgroundAsync()
    {
        ExtensionRegistry.EventRaised += OnExtensionEventRaised;
        return Task.Run(() =>
        {
            ExtensionStore.LoadInstalled();
            PerfLog.Startup("extensions loaded");
            dispatcher.Enqueue(() =>
            {
                ApplyVisualiserState();
                RaiseExtensionState();
                BroadcastCurrentMediaToExtensions();
                if (ShowLyrics) RaiseSidebarVisibility(true);
                ExtensionsReloaded?.Invoke();
            });
        });
    }

    // Events raised by extensions that the player acts on.
    private void OnExtensionEventRaised(string eventName, System.Text.Json.JsonElement? payload)
    {
        if (eventName == PlayerEvents.Seek && payload is { ValueKind: System.Text.Json.JsonValueKind.Object } seek
            && seek.TryGetProperty("positionMs", out var positionMs) && positionMs.TryGetDouble(out var ms))
        {
            dispatcher.Enqueue(() => Seek(ms));
        }
        else if (eventName == PlayerEvents.ShowVisualisation)
        {
            dispatcher.Enqueue(OnShowVisualisationRequested);
        }
        else if (eventName == PlayerEvents.ReopenAsAlbumArt)
        {
            dispatcher.Enqueue(() => Run(OnReopenAsAlbumArtRequestedAsync));
        }
        else if (eventName == PlayerEvents.CloseSidebar)
        {
            dispatcher.Enqueue(() => { if (ShowLyrics) ToggleSidebarCommand.Execute(null); });
        }
    }

    // Raised on the UI thread once extensions have reloaded after an install or removal.
    public event Action? ExtensionsReloaded;

    // The element an extension attached to the sidebar slot. Null until one attaches.
    [ObservableProperty]
    public partial Microsoft.UI.Xaml.UIElement? SidebarElement { get; set; }

    // The element an extension attached to the homepage action slot. Null until one attaches.
    [ObservableProperty]
    public partial Microsoft.UI.Xaml.UIElement? HomeActionElement { get; set; }

    // Extensions load in the background, so they can be missing at construction. Subscribe to each one once it exists.
    private readonly HashSet<ExtensionHost> subscribedHosts = new();

    public void SubscribeExtensionViews()
    {
        foreach (var host in ExtensionRegistry.Hosts)
        {
            if (!subscribedHosts.Add(host)) continue;
            host.ViewAttached += OnViewAttached;
        }
    }

    private void OnViewAttached(string slot, Microsoft.UI.Xaml.UIElement element)
    {
        if (slot == PlayerEvents.SidebarSlotName) dispatcher.Enqueue(() => SidebarElement = element);
        else if (slot == PlayerEvents.HomeActionSlotName) dispatcher.Enqueue(() => HomeActionElement = element);
    }

    // Reloads every extension after an install or removal, so new extensions work without a restart.
    private void ReloadExtensionsAfterChangeInBackground() =>
        ExtensionLifecycle.ReloadProvidersInBackground(dispatcher, () =>
        {
            ApplyVisualiserState();
            RaiseExtensionState();
            BroadcastCurrentMediaToExtensions();
            if (ShowLyrics) RaiseSidebarVisibility(true);
            ExtensionLifecycle.RefreshShellMenuInBackground();
            ExtensionsReloaded?.Invoke();
        });

    internal PlayerViewModel(IPlaybackService playback, IFilePicker picker, IFolderPicker folderPicker, IUiDispatcher dispatcher, IClipboardImage clipboardImage,
        IStreamingService? streaming = null, IReadOnlyList<IStreamingPlayback>? streamingPlayback = null, IAnimatedArtworkSource? animatedArtworkSource = null)
    {
        this.animatedArtworkSource = animatedArtworkSource ?? AppleAnimatedArtworkSource.Instance;
        mediaPlayback = playback;
        this.streamingPlayback = streamingPlayback ?? [];
        this.playback = playback;
        this.streaming = streaming ?? StreamingService.Instance;
        this.picker = picker;
        this.folderPicker = folderPicker;
        this.dispatcher = dispatcher;
        this.clipboardImage = clipboardImage;
        snapshots = new SnapshotService(() => playback as IAdvancedPlaybackService, clipboardImage);
        foreach (var engine in Engines)
        {
            engine.Failed += OnPlaybackFailed;
            if (engine is IPlaybackCompletionSource completion) completion.Completed += OnPlaybackCompleted;
            if (engine is IContinuousPlayback continuous) continuous.NowPlayingChanged += OnNowPlayingChanged;
        }
        if (mediaPlayback is MpvPlaybackService mpvOverlap)
        {
            mpvOverlap.TrackAdvanced += OnOverlapTrackAdvanced;
            mpvOverlap.VideoSizeChanged += OnVideoSizeChanged;
        }
        ExtensionHost.Services["player.writeWithPlaybackPaused"] = payload =>
            WriteWithPlaybackPausedAsync(PathOf(payload), () => ExtensionRegistry.InvokeFirst(ExtensionRegistry.SaveRequest, payload));
        ExtensionHost.Services[PlayerEvents.OpenMediaService] = _ => InvokeOnUiAsync(() => OpenFilesCommand.Execute(null));
        ExtensionHost.Services[PlayerEvents.AddMediaFoldersService] = _ => InvokeOnUiAsync(() => OpenFolderCommand.Execute(null));
        ExtensionHost.Services[PlayerEvents.OpenSettingsService] = _ => InvokeOnUiAsync(OpenSettings);
        ExtensionHost.Services["host.openPaths"] = payload => InvokeOnUiAsync(async () =>
        {
            if (PathsOf(payload) is { Length: > 0 } paths) await OpenAsync(paths, scanFolder: false);
        });
        ExtensionHost.Services["host.queuePaths"] = payload => InvokeOnUiAsync(async () =>
        {
            if (PathsOf(payload) is { Length: > 0 } paths)
            {
                var startIndex = payload is { ValueKind: System.Text.Json.JsonValueKind.Object } obj &&
                                 obj.TryGetProperty("startIndex", out var idx) && idx.TryGetInt32(out var i) ? i : 0;
                await SetQueuePathsAsync(paths, startIndex);
            }
        });
        ExtensionHost.Services["host.shufflePaths"] = payload => InvokeOnUiAsync(async () =>
        {
            if (PathsOf(payload) is { Length: > 0 } paths) await OpenShuffledAsync(paths);
        });
        ExtensionHost.Services["host.closePathsUnderRoot"] = payload =>
        {
            var rootPath = payload is { ValueKind: System.Text.Json.JsonValueKind.Object } obj &&
                           obj.TryGetProperty("rootPath", out var rp) ? rp.GetString() : null;
            if (string.IsNullOrWhiteSpace(rootPath))
                return Task.FromResult<System.Text.Json.JsonElement?>(null);

            var tcs = new TaskCompletionSource<System.Text.Json.JsonElement?>();
            dispatcher.Enqueue(async () =>
            {
                try
                {
                    await ClosePathsUnderRootAsync(rootPath);
                    tcs.TrySetResult(null);
                }
                catch (Exception ex) { tcs.TrySetException(ex); }
            });
            return tcs.Task;
        };
        ExtensionHost.Services["host.showNotice"] = payload => InvokeOnUiAsync(() =>
        {
            if (payload is { ValueKind: System.Text.Json.JsonValueKind.Object } obj &&
                obj.TryGetProperty("message", out var msg) && msg.GetString() is { Length: > 0 } message)
            {
                var glyph = obj.TryGetProperty("glyph", out var g) ? g.GetString() : null;
                ShowStatusNotice(message, glyph);
            }
        });
        var (savedVis, savedVisMode) = PlayerSettingsStore.Instance.LoadVisualisation();
        restoringSettings = true;
        try
        {
            Visualisation = savedVis;
            VisualiserMode = savedVisMode;
            SeekBackSeconds = PlayerSettingsStore.Instance.SeekBackSeconds;
            SeekForwardSeconds = PlayerSettingsStore.Instance.SeekForwardSeconds;
        }
        finally { restoringSettings = false; }
        ApplyVisualiserState();
        ApplyCrossfadeSettings();
        _ = Task.Run(async () =>
        {
            await Task.Delay(500).ConfigureAwait(false);
            await RefreshEqualiserStatusAsync().ConfigureAwait(false);
            await RefreshDiscAvailabilityAsync().ConfigureAwait(false);
        });
    }

    private bool restoringSettings;

    // Runs a UI command requested by an extension on the UI thread and returns straight away.
    private Task<System.Text.Json.JsonElement?> InvokeOnUiAsync(Action action)
    {
        dispatcher.Enqueue(action);
        return Task.FromResult<System.Text.Json.JsonElement?>(null);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(VisualiserBackdropVisibility))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(IsVisualisationActive))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    [NotifyPropertyChangedFor(nameof(VideoControlsVisibility))]
    [NotifyPropertyChangedFor(nameof(NoMediaVisibility))]
    [NotifyPropertyChangedFor(nameof(CanVisualise))]
    [NotifyPropertyChangedFor(nameof(CanControl))]
    [NotifyPropertyChangedFor(nameof(CanSetVideoFit))]
    [NotifyPropertyChangedFor(nameof(CanFullScreen))]
    [NotifyPropertyChangedFor(nameof(CanOpenFileLocation))]
    [NotifyPropertyChangedFor(nameof(CanShareCurrent))]
    [NotifyPropertyChangedFor(nameof(IsMusic))]
    [NotifyPropertyChangedFor(nameof(ShowQueueTabs))]
    [NotifyPropertyChangedFor(nameof(CanShowTracks))]
    [NotifyPropertyChangedFor(nameof(HasPrevious))]
    [NotifyPropertyChangedFor(nameof(HasNext))]
    [NotifyPropertyChangedFor(nameof(CanShuffle))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvanced))]
    [NotifyPropertyChangedFor(nameof(CanMute))]
    [NotifyPropertyChangedFor(nameof(CanRepeat))]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    [NotifyPropertyChangedFor(nameof(CanSelectSubtitleTracks))]
    public partial bool HasMedia { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanControl))]
    [NotifyPropertyChangedFor(nameof(CanVisualise))]
    [NotifyPropertyChangedFor(nameof(CanSetVideoFit))]
    [NotifyPropertyChangedFor(nameof(CanFullScreen))]
    [NotifyPropertyChangedFor(nameof(CanOpenFileLocation))]
    [NotifyPropertyChangedFor(nameof(CanShareCurrent))]
    [NotifyPropertyChangedFor(nameof(IsMusic))]
    [NotifyPropertyChangedFor(nameof(CanShowTracks))]
    [NotifyPropertyChangedFor(nameof(HasPrevious))]
    [NotifyPropertyChangedFor(nameof(HasNext))]
    [NotifyPropertyChangedFor(nameof(CanShuffle))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvanced))]
    [NotifyPropertyChangedFor(nameof(CanMute))]
    [NotifyPropertyChangedFor(nameof(CanRepeat))]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    [NotifyPropertyChangedFor(nameof(CanSelectSubtitleTracks))]
    [NotifyPropertyChangedFor(nameof(CanOpenSource))]
    [NotifyPropertyChangedFor(nameof(BusyVisibility))]
    public partial bool IsBusy { get; set; }

    public bool CanOpenSource => !IsBusy;
    public Visibility NoMediaVisibility => (!HasMedia).ToVisibility();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyDisc))]
    public partial bool HasAudioCd { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnyDisc))]
    public partial bool HasDvd { get; set; }
    public bool HasAnyDisc => HasAudioCd || HasDvd;
    private bool scanningDiscs;

    public async Task RefreshDiscAvailabilityAsync()
    {
        if (scanningDiscs || disposed) return;
        scanningDiscs = true;
        try
        {
            // Only offer a disc type when that disc is actually inserted and ready, matching what its Open command would play.
            var (hasAudioCd, hasDvd) = await Task.Run(() =>
                (DiscHelper.FindReadyDrive(dvd: false) != null, DiscHelper.FindReadyDrive(dvd: true) != null));
            dispatcher.Enqueue(() =>
            {
                if (disposed) return;
                HasAudioCd = hasAudioCd;
                HasDvd = hasDvd;
            });
        }
        // A failed optical drive probe means no disc is shown as available, which is the safe default.
        catch (Exception ex)
        {
            AppLog.Append("crash.log", $"Optical drive probe failed: {ex}");
        }
        finally { scanningDiscs = false; }
    }
    public Visibility BusyVisibility => IsBusy.ToVisibility();

    [ObservableProperty] public partial string Error { get; set; } = "";
    [ObservableProperty] public partial string StatusMessage { get; set; } = "";
    public string? StatusNoticeGlyph { get; private set; }

    public void ShowStatusNotice(string message, string? glyph = null)
    {
        StatusNoticeGlyph = glyph;
        StatusMessage = message;
    }

    // Plain status messages are not extension notices, so they keep the default icon.
    partial void OnStatusMessageChanged(string value)
    {
        IsExtensionNotice = false;
        if (string.IsNullOrEmpty(value)) StatusNoticeGlyph = null;
    }

    [ObservableProperty] public partial bool RestartPending { get; set; }

    // Set when an extension is installed or removed, so the notice can show that extension's own icon.
    [ObservableProperty] public partial string ExtensionNoticeGlyph { get; set; } = "";

    // Set when the extension that changed has a PNG icon. Takes priority over ExtensionNoticeGlyph.
    private string _extensionNoticeIconPath = "";

    public string ExtensionNoticeIconPath
    {
        get => _extensionNoticeIconPath;
        set => SetProperty(ref _extensionNoticeIconPath, value);
    }

    [ObservableProperty] public partial bool IsExtensionNotice { get; set; }

    // Saved position offered to the user for the file that was just opened, in milliseconds. Zero when there is no offer.
    [ObservableProperty] public partial long ResumeOfferMs { get; set; }

    public void RequestRestart(string message)
    {
        StatusMessage = message;
        RestartPending = true;
    }

    public void AcceptResumeOffer()
    {
        var target = ResumeOfferMs;
        ResumeOfferMs = 0;
        if (target > 0) Seek(target);
    }

    public void DismissResumeOffer() => ResumeOfferMs = 0;

    // Streams and discs have no stable position to return to, so they never resume.
    private void OfferOrResume(string path)
    {
        var start = ResumeStore.StartFor(path, resumable: Properties?.IsStream != true && !MediaSource.IsDisc(path));
        pendingAutoResumeMs = start.Kind == ResumeStartKind.Seek ? start.PositionMs : 0;
        ResumeOfferMs = start.Kind == ResumeStartKind.Offer ? start.PositionMs : 0;
    }

    // Auto-resume waits until the file reports itself as seekable, which only happens after the first refresh.
    private long pendingAutoResumeMs;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(VisualiserBackdropVisibility))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(IsVisualisationActive))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    [NotifyPropertyChangedFor(nameof(VideoControlsVisibility))]
    [NotifyPropertyChangedFor(nameof(NoMediaVisibility))]
    [NotifyPropertyChangedFor(nameof(CanVisualise))]
    [NotifyPropertyChangedFor(nameof(CanSetVideoFit))]
    [NotifyPropertyChangedFor(nameof(CanFullScreen))]
    [NotifyPropertyChangedFor(nameof(CanOpenFileLocation))]
    [NotifyPropertyChangedFor(nameof(CanShareCurrent))]
    [NotifyPropertyChangedFor(nameof(IsMusic))]
    [NotifyPropertyChangedFor(nameof(CanShowTracks))]
    [NotifyPropertyChangedFor(nameof(TrackArtistAlbum))]
    [NotifyPropertyChangedFor(nameof(FullTrackInfoSummary))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvanced))]
    [NotifyPropertyChangedFor(nameof(CanMute))]
    [NotifyPropertyChangedFor(nameof(CanRepeat))]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    [NotifyPropertyChangedFor(nameof(CanSelectSubtitleTracks))]
    [NotifyPropertyChangedFor(nameof(ShowQueueTabs))]
    public partial MediaProperties? Properties { get; set; }

    /// <summary>The current album's animated cover, shown over the still art while it plays; null when it has none.</summary>
    [ObservableProperty] public partial Uri? AnimatedArtwork { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseGlyph))]
    public partial string PlayPauseText { get; set; } = Strings.Get("Vm_Play.Text");
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseGlyph))]
    public partial bool IsPlaying { get; set; }
    [ObservableProperty] public partial bool CanSeek { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMute))]
    public partial bool CanSetVolume { get; set; }
    [ObservableProperty] public partial double Position { get; set; }
    [ObservableProperty] public partial double Duration { get; set; } = 1;

    // Overall playback progress 0..1, used by the chapter progress row under the seek slider.
    public double SeekProgress => Duration > 0 ? Math.Clamp(Position / Duration, 0, 1) : 0;

    partial void OnPositionChanged(double value)
    {
        OnPropertyChanged(nameof(SeekProgress));
        UpdateCurrentChapter(value);
    }

    // The chapter the playhead is currently inside: the last chapter starting at or before Position.
    [ObservableProperty] public partial ChapterItem? CurrentChapter { get; set; }

    private void UpdateCurrentChapter(double positionMs)
    {
        var current = PlaybackTiming.ChapterAt(Chapters, positionMs);
        if (!Equals(CurrentChapter, current)) CurrentChapter = current;
        var intro = PlaybackTiming.IntroAt(current, positionMs);
        if (!Equals(IntroChapter, intro))
        {
            IntroChapter = intro;
            OnPropertyChanged(nameof(SkipIntroVisibility));
        }
    }

    // Set only while playback is inside a chapter whose title marks it as an intro.
    public ChapterItem? IntroChapter { get; private set; }
    public Visibility SkipIntroVisibility => (IntroChapter != null).ToVisibility();

    public void SkipIntro()
    {
        if (IntroChapter is { } intro) SeekToChapterAt(intro.EndMs);
    }
    partial void OnDurationChanged(double value) => OnPropertyChanged(nameof(SeekProgress));
    [ObservableProperty] public partial string Elapsed { get; set; } = "0:00 / 0:00";
    [ObservableProperty] public partial string CurrentTimeText { get; set; } = "0:00";
    [ObservableProperty] public partial string TotalTimeText { get; set; } = "0:00";
    [ObservableProperty] public partial string RemainingTimeText { get; set; } = "0:00";
    [ObservableProperty] public partial string LeftTimeText { get; set; } = "0:00";

    public string FullTrackInfoSummary => Properties == null ? "" : string.IsNullOrWhiteSpace(TrackArtistAlbum)
        ? Properties.Title
        : $"{Properties.Title} — {TrackArtistAlbum}";
    private int volume = PlayerSettingsStore.Instance.LoadVolume();
    // Upper slider bound: 100 plus the user's volume boost setting.
    public int MaxVolume => 100 + PlayerSettingsStore.Instance.LoadVolumeBoostPercent();
    public void ApplyVolumeBoost()
    {
        if (mediaPlayback is MpvPlaybackService mpv) mpv.VolumeBoostPercent = PlayerSettingsStore.Instance.LoadVolumeBoostPercent();
        OnPropertyChanged(nameof(MaxVolume));
    }
    public int Volume
    {
        get => volume;
        set
        {
            if (!SetProperty(ref volume, value)) return;
            PlayerSettingsStore.Instance.SaveVolume(Math.Min(value, 100));
            OnPropertyChanged(nameof(MuteGlyph));
            Guard(() => { if (CanSetVolume) playback.Volume = Math.Clamp(value, 0, MaxVolume); });
            // Moving above zero while muted unmutes; dropping to zero mutes.
            if (value > 0 && IsMuted) SetMuted(false);
            else if (value <= 0 && !IsMuted) SetMuted(true);
        }
    }
    [ObservableProperty] public partial bool ShowProperties { get; set; }
    [ObservableProperty] public partial bool ShowQueue { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullScreenText))]
    [NotifyPropertyChangedFor(nameof(FullScreenGlyph))]
    public partial bool IsFullScreen { get; set; }
    [ObservableProperty] public partial string StreamAddress { get; set; } = "";
    [ObservableProperty] public partial string StreamError { get; set; } = "";
    [ObservableProperty] public partial string AdvancedCommand { get; set; } = "";
    [ObservableProperty] public partial string AdvancedProperty { get; set; } = "";
    [ObservableProperty] public partial string AdvancedValue { get; set; } = "";
    [ObservableProperty] public partial PlaybackRequirement AvailableFeatures { get; set; }
    public string FullScreenText => IsFullScreen ? Strings.Get("Vm_Exit_Fullscreen.Text") : Strings.Get("Vm_Fullscreen.Text");
    public string FullScreenGlyph => IsFullScreen ? "\uE73F" : "\uE740";
    [ObservableProperty] public partial string AdvancedOutput { get; set; } = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsZoomedToFill))]
    [NotifyPropertyChangedFor(nameof(VideoFitText))]
    [NotifyPropertyChangedFor(nameof(VideoFitGlyph))]
    public partial VideoFitMode FitMode { get; set; }
    public bool IsZoomedToFill => FitMode == VideoFitMode.Fill;
    // Last aspect override chosen from the menu; "-1" means automatic.
    [ObservableProperty]
    public partial string AspectOverride { get; set; } = "-1";
    [ObservableProperty]
    public partial double VideoAspect { get; set; }
    public string VideoFitText => IsZoomedToFill ? Strings.Get("Vm_Original_Fit.Text") : Strings.Get("Vm_Zoom_To_Fill.Text");
    public string VideoFitGlyph => IsZoomedToFill ? "\uE9A6" : "\uE799";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MuteGlyph))]
    [NotifyPropertyChangedFor(nameof(MuteText))]
    public partial bool IsMuted { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRepeating))]
    [NotifyPropertyChangedFor(nameof(ShowRepeatOffSlash))]
    [NotifyPropertyChangedFor(nameof(RepeatGlyph))]
    [NotifyPropertyChangedFor(nameof(RepeatText))]
    [NotifyPropertyChangedFor(nameof(HasPrevious))]
    [NotifyPropertyChangedFor(nameof(HasNext))]
    public partial RepeatMode RepeatMode { get; set; }
    [ObservableProperty] public partial double PlaybackSpeed { get; set; } = 1.0;
    [ObservableProperty] public partial bool IsPitchPreserved { get; set; } = true;
    [ObservableProperty] public partial SoundProfile SoundProfile { get; set; }
    [ObservableProperty] public partial bool IsEqualiserInstalled { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowShuffleOffSlash))]
    [NotifyPropertyChangedFor(nameof(HasPrevious))]
    [NotifyPropertyChangedFor(nameof(HasNext))]
    public partial bool IsShuffling { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    public partial IReadOnlyList<PlaybackTrack> AudioTracks { get; set; } = Array.Empty<PlaybackTrack>();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelectSubtitleTracks))]
    public partial IReadOnlyList<PlaybackTrack> SubtitleTracks { get; set; } = Array.Empty<PlaybackTrack>();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelectVideoTracks))]
    public partial IReadOnlyList<PlaybackTrack> VideoTracks { get; set; } = Array.Empty<PlaybackTrack>();

    public string MuteGlyph => IsMuted ? "\uE74F" : Volume switch
    {
        <= 0 => "\uE992",
        <= 33 => "\uE993",
        <= 66 => "\uE994",
        _ => "\uE995"
    };
    public string MuteText => IsMuted ? Strings.Get("Vm_Unmute.Text") : Strings.Get("Vm_Mute.Text");
    public bool CanUseAdvanced => CanControl && playback is IAdvancedPlaybackService
        && Properties != null && !MediaSource.IsMidi(Properties.Path);
    public bool CanMute => CanSetVolume;

    /// <summary>
    /// True while the item plays through an engine that never hands the app its audio (Apple Music plays inside Apple's
    /// protected web player), so visualisers, sound profiles and playback effects cannot apply to it.
    /// </summary>
    public bool AreEffectsUnavailable => CanControl && Properties != null && playback is not IAdvancedPlaybackService;
    public bool CanRepeat => CanControl;
    public bool IsRepeating => RepeatMode != RepeatMode.Off;
    private bool RepeatsAll => RepeatMode == RepeatMode.All;
    public bool ShowRepeatOffSlash => !CanRepeat || !IsRepeating;
    public bool ShowShuffleOffSlash => !CanShuffle || !IsShuffling;
    public string RepeatGlyph => RepeatMode == RepeatMode.One ? "\uE8ED" : "\uE8EE";
    public string RepeatText => RepeatMode switch
    {
        RepeatMode.All => Strings.Get("Vm_Repeat_All.Text"),
        RepeatMode.One => Strings.Get("Vm_Repeat_One.Text"),
        _ => Strings.Get("Vm_Repeat_Off.Text")
    };
    public bool CanSelectAudioTracks => CanUseAdvanced && !IsVisualising && AudioTracks.Count > 0;
    public bool CanSelectSubtitleTracks => CanUseAdvanced && Properties?.IsVideo == true && SubtitleTracks.Count > 0;
    public bool CanSelectVideoTracks => CanUseAdvanced && VideoTracks.Count > 1;
    public bool CanSetVideoFit => CanControl && Properties?.IsVideo == true;
    public bool CanFullScreen => CanControl;
    public bool CanShowTracks => CanUseAdvanced && Properties?.IsVideo == true;
    public bool IsMusic => HasMedia && Properties?.IsVideo != true;
    public string TrackArtistAlbum => Properties == null ? "" : string.Join(" • ", new[] { Properties.Artist, Properties.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));

    // 360° view: only files whose metadata marks them as spherical enter this mode.
    public bool IsSphericalVideo => Properties?.IsSpherical == true;
    [ObservableProperty] internal partial SphericalView SphericalViewState { get; set; } = SphericalView.Default;

    public void LookAround(double yawDegrees, double pitchDegrees) =>
        UpdateSphericalView(view => view.Look(yawDegrees, pitchDegrees));

    public void ZoomSphericalView(double fovDegrees) =>
        UpdateSphericalView(view => view.Zoom(fovDegrees));

    public void ResetSphericalView() => UpdateSphericalView(_ => SphericalView.Default);

    private void UpdateSphericalView(Func<SphericalView, SphericalView> change)
    {
        if (!IsSphericalVideo) return;
        SphericalViewState = change(SphericalViewState);
        if (playback is MpvPlaybackService mpv) mpv.SetSphericalView(IsSphericalVideo, SphericalViewState);
    }

    // Pushes the background and palette options to the visualiser renderer, if one is loaded.
    private void ApplyVisualiserState()
    {
        if (!VisualiserExtensionLoaded) return;
        FrameRendererFacade.SetTransparentBackground(!VisualiserMode);
        FrameRendererFacade.SetUseAlbumArtColours(PlayerSettingsStore.Instance.LoadUseAlbumArtVisualiserColors());
        VisualiserPalette.Apply(Properties?.AlbumArt);
        FrameRendererFacade.SelectPreset();
    }

    public void RefreshVisualiserPalette()
    {
        if (!VisualiserExtensionLoaded) return;
        FrameRendererFacade.SetUseAlbumArtColours(PlayerSettingsStore.Instance.LoadUseAlbumArtVisualiserColors());
        VisualiserPalette.Apply(Properties?.AlbumArt);
    }

    [ObservableProperty] public partial bool ShowLyrics { get; set; }

    // Reported by the lyrics extension. The player only needs to know whether any lyric lines exist, to gate its controls.
    public bool HasLyrics { get; private set; }
    public bool IsLoadingLyrics { get; private set; }

    [RelayCommand]
    private void ToggleFullScreen()
    {
        if (CanFullScreen) FullScreenRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void RequestStream()
    {
        if (IsBusy) return;
        StreamError = "";
        StreamRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task OpenStreamAsync()
    {
        StreamError = "";
        await GuardAsync(async () =>
        {
            var address = MediaSource.ValidateStream(StreamAddress);
            await OpenAsync(new[] { address });
            StreamError = Error;
        }, ex => StreamError = ex.Message);
    }

    [RelayCommand]
    private void RequestAdvancedConsole()
    {
        if (!CanUseAdvanced)
        {
            Error = Strings.Get("Vm_Advanced_Console_Unavailable.Text");
            return;
        }
        AdvancedConsoleRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ExecuteAdvancedInput() => RunAdvancedCommand(AdvancedCommand);
    [RelayCommand]
    private void ReadAdvancedInput() => QueryAdvancedProperty(AdvancedProperty.Trim());
    [RelayCommand]
    private void WriteAdvancedInput() => SetAdvancedProperty(AdvancedProperty.Trim(), AdvancedValue);
    [RelayCommand]
    private void QueryAdvancedCatalog(string name)
    {
        AdvancedProperty = name;
        QueryAdvancedProperty(name);
    }

    public bool CanRunAdvancedAction(AdvancedPlaybackAction action) => CanUseAdvanced
        && (AvailableFeatures & action.Requires) == action.Requires
        && !(IsVisualising && (action.Requires & PlaybackRequirement.MultipleAudio) != 0);

    [RelayCommand]
    private void RunAdvancedAction(AdvancedPlaybackAction action)
    {
        if (!CanRunAdvancedAction(action))
        {
            Error = Strings.Get("Vm_Action_Unavailable.Text");
            return;
        }
        if (action.Label.StartsWith("Action_Aspect_", StringComparison.Ordinal))
            AspectOverride = action.Command["set video-aspect-override ".Length..];
        RunAdvancedCommand(action.Command);
    }

    [RelayCommand]
    private void ToggleVideoFit()
    {
        if (!CanSetVideoFit) return;
        FitMode = PlaybackModes.ToggledFit(FitMode);
    }

    [RelayCommand]
    private void SelectVideoFit(string option)
    {
        if (!CanSetVideoFit) return;
        if (Enum.TryParse<VideoFitMode>(option, out var selected) && Enum.IsDefined(selected)) FitMode = selected;
        else Error = Strings.Format("Vm_Unknown_Video_Fit.Text", option);
    }

    [RelayCommand]
    private void ToggleMute() => SetMuted(!IsMuted);

    private void SetMuted(bool muted)
    {
        if (!CanMute || IsMuted == muted) return;
        Guard(() =>
        {
            playback.IsMuted = muted;
            IsMuted = muted;
        });
    }

    [RelayCommand]
    private void SelectSpeed(string option)
    {
        if (!CanUseAdvanced) return;
        if (!double.TryParse(option, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) || speed <= 0) return;
        UseAdvanced(service =>
        {
            service.WriteProperty("speed", speed.ToString("0.##", CultureInfo.InvariantCulture));
            PlaybackSpeed = speed;
        });
    }

    [RelayCommand]
    private void TogglePreservePitch()
    {
        var next = !IsPitchPreserved;
        if (CanUseAdvanced)
        {
            UseAdvanced(service =>
            {
                var preserved = MpvValues.IsEnabled(service.ReadProperty("audio-pitch-correction"));
                next = !preserved;
                service.WriteProperty("audio-pitch-correction", next ? "yes" : "no");
            });
        }
        IsPitchPreserved = next;
    }

    public async Task RefreshEqualiserStatusAsync()
    {
        try
        {
            var installed = await EqualiserBridge.IsInstalledAsync();
            dispatcher.Enqueue(() =>
            {
                if (!disposed) IsEqualiserInstalled = installed;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Equaliser status check failed: {ex}");
        }
    }

    [RelayCommand]
    private async Task OpenEqualiserAsync()
    {
        if (!IsEqualiserInstalled) return;
        await GuardAsync(EqualiserBridge.LaunchAsync);
    }

    [RelayCommand]
    private static async Task InstallEqualiserAsync()
    {
        await Windows.System.Launcher.LaunchUriAsync(new Uri(EqualiserBridge.ReleasesUrl));
    }

    [RelayCommand]
    private void SelectSoundProfile(string option)
    {
        if (!Enum.TryParse<SoundProfile>(option, out var profile) || !Enum.IsDefined(profile)) return;
        var state = new EqualiserState
        {
            Enabled = profile != SoundProfile.Off,
            Profile = profile.ToString(),
            Bands = EqualiserBridge.GetPresetBands(profile)
        };
        EqualiserBridge.WriteState(state);
        lastEqualiserRevision = state.Revision;
        SoundProfile = profile;
        if (CanUseAdvanced)
        {
            var filter = EqualiserBridge.BuildMpvFilter(state);
            UseAdvanced(service => service.WriteProperty("af", filter));
        }
    }

    [RelayCommand]
    private void ToggleRepeat()
    {
        if (!CanRepeat) return;
        RepeatMode = PlaybackModes.NextRepeat(RepeatMode, queue.HasMultiple);
        if (CanUseAdvanced)
        {
            UseAdvanced(service =>
            {
                service.WriteProperty("loop-file", RepeatMode == RepeatMode.One ? "inf" : "no");
                Refresh();
            });
        }
        NotifyNavigation();
    }

    [RelayCommand]
    private void ToggleShuffle()
    {
        if (!CanShuffle) return;
        IsShuffling = !IsShuffling;
        queue.RefreshShuffleAfterChange(IsShuffling);
        QueueShuffleChanging?.Invoke(this, EventArgs.Empty);
        RebuildQueueItems();
        NotifyNavigation();
    }

    [RelayCommand]
    private void SelectAudioTrack(string option) => SelectTrack(option, AudioTracks, "aid", CanSelectAudioTracks);

    [RelayCommand]
    private void SelectSubtitleTrack(string option) => SelectTrack(option, SubtitleTracks, "sid", CanSelectSubtitleTracks);

    [RelayCommand]
    private void SelectSecondarySubtitleTrack(string option) =>
        SelectTrack(option, SubtitleTracks, "secondary-sid", CanSelectSubtitleTracks);

    [RelayCommand]
    private void SelectVideoTrack(string option) => SelectTrack(option, VideoTracks, "vid", CanSelectVideoTracks);

    private void SelectTrack(string option, IReadOnlyList<PlaybackTrack> tracks, string property, bool available)
    {
        if (!available) return;
        if (option != "no" && (!int.TryParse(option, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            || !tracks.Any(track => track.Id == id)))
        {
            Error = Strings.Get("Vm_Track_No_Longer_Available.Text");
            return;
        }
        UseAdvanced(service =>
        {
            service.WriteProperty(property, option);
            // Keep mpv's own subtitle drawing off, so the overlay is the only renderer.
            service.WriteProperty("sub-visibility", PlayerSettings.SubtitleStyle.MpvVisibility);
            Refresh();
        });
    }

    // sub-text is unavailable whenever no cue is showing, so a failed read means no text.
    private static string ReadOptionalProperty(IAdvancedPlaybackService service, string name)
    {
        try { return service.ReadProperty(name); }
        catch (InvalidOperationException) { return string.Empty; }
    }

    public void RunAdvancedCommand(string command) => UseAdvanced(service =>
    {
        service.ExecuteCommand(command);
        AdvancedOutput = Strings.Get("Vm_Command_Sent.Text");
        Refresh();
    });

    public void QueryAdvancedProperty(string name) => UseAdvanced(service => AdvancedOutput = service.ReadProperty(name));

    // Subtitle and audio timing offsets, in seconds, as mpv's sub-delay and audio-delay.
    public double ReadTrackDelay(string property)
    {
        double value = 0;
        UseAdvanced(service =>
        {
            if (MpvValues.TryParseFinite(service.ReadProperty(property), out var parsed))
                value = parsed;
        });
        return value;
    }

    public void WriteTrackDelay(string property, double seconds) => UseAdvanced(service =>
        service.WriteProperty(property, MpvValues.FormatDelay(seconds)));
    public void SetAdvancedProperty(string name, string value) => UseAdvanced(service =>
    {
        service.WriteProperty(name, value);
        AdvancedOutput = $"{name} = {service.ReadProperty(name)}";
        Refresh();
    });

    // Video colour adjustments are mpv integers in the range -100..100.
    // Video enhancements are applied as a vf chain (eq, yadif) plus the deband option.
    // They don't depend on the advanced-mode gate.
    private bool CanUseVideoEnhancements => CanControl && playback is IAdvancedPlaybackService;

    private readonly Dictionary<string, double> videoAdjustments = new()
    {
        ["brightness"] = 0, ["contrast"] = 0, ["saturation"] = 0, ["gamma"] = 0, ["hue"] = 0
    };
    private bool videoDeinterlace;
    private bool videoDeband;
    private string appliedVideoChain = string.Empty;
    private bool appliedVideoDeband;

    public double ReadVideoAdjustment(string name) => videoAdjustments.GetValueOrDefault(name);

    public void WriteVideoAdjustment(string name, double value)
    {
        videoAdjustments[name] = value;
        ApplyVideoEnhancements();
    }

    public void SetVideoAdjustmentValue(string name, double value) => videoAdjustments[name] = value;

    public void ApplyVideoEnhancementsNow() => ApplyVideoEnhancements();

    public void SetVideoFlag(string name, bool enabled)
    {
        if (name == "deinterlace") videoDeinterlace = enabled;
        else if (name == "deband") videoDeband = enabled;
        ApplyVideoEnhancements();
    }

    public bool ReadVideoFlag(string name) => name switch
    {
        "deinterlace" => videoDeinterlace,
        "deband" => videoDeband,
        _ => false
    };

    private void ApplyVideoEnhancements()
    {
        if (!CanUseVideoEnhancements) return;
        var chain = VideoFilterChain.Build(videoAdjustments, videoDeinterlace);
        if (chain == appliedVideoChain && videoDeband == appliedVideoDeband) return;
        // Nothing enabled and nothing applied yet: leave mpv's filter chain untouched.
        if (chain.Length == 0 && !videoDeband && appliedVideoChain.Length == 0) return;
        Guard(() =>
        {
            var service = (IAdvancedPlaybackService)playback;
            service.WriteProperty("vf", chain);
            service.WriteProperty("deband", MpvValues.ToFlag(videoDeband));
            appliedVideoChain = chain;
            appliedVideoDeband = videoDeband;
        });
    }

    [RelayCommand]
    private void ClearAbLoop() => UseAdvanced(service =>
    {
        service.WriteProperty("ab-loop-a", "no");
        service.WriteProperty("ab-loop-b", "no");
        AdvancedOutput = Strings.Get("Vm_AB_Loop_Cleared.Text");
    });

    private void UseAdvanced(Action<IAdvancedPlaybackService> action)
    {
        if (!CanUseAdvanced)
        {
            Error = Strings.Get("Vm_Open_Non_Midi.Text");
            return;
        }
        Error = "";
        Guard(() => action((IAdvancedPlaybackService)playback), ex => AdvancedOutput = ex.Message);
    }

    public IReadOnlyList<AudioDeviceInfo> GetAudioDevices()
    {
        if (playback is not IAdvancedPlaybackService service) return [];
        try { return service.GetAudioDevices(); }
        catch (Exception ex)
        {
            Error = ex.Message;
            return [];
        }
    }

    public void SetAudioDevice(string device)
    {
        if (playback is not IAdvancedPlaybackService service || device.Length == 0) return;
        Guard(() => service.WriteProperty("audio-device", device), ex => Error = ex.Message);
    }

    public void ApplySubtitleStyle()
    {
        if (!CanUseAdvanced) return;
        var style = PlayerSettingsStore.Instance.LoadSubtitleStyle();
        CurrentSubtitleStyle = style;
        UseAdvanced(service =>
        {
            foreach (var (name, value) in style.ToMpvProperties())
                service.WriteProperty(name, value);
            service.WriteProperty("sub-visibility", PlayerSettings.SubtitleStyle.MpvVisibility);
        });
    }

    private PlayerSettings.SubtitleStyle? currentSubtitleStyle;

    internal PlayerSettings.SubtitleStyle CurrentSubtitleStyle
    {
        get => currentSubtitleStyle ??= PlayerSettingsStore.Instance.LoadSubtitleStyle();
        private set { currentSubtitleStyle = value; OnPropertyChanged(); }
    }

    private string subtitleText = "";

    // Current subtitle cue, read from mpv each refresh and drawn by the WinUI overlay.
    public string SubtitleText
    {
        get => subtitleText;
        private set
        {
            if (subtitleText == value) return;
            subtitleText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleVisibility));
        }
    }

    private string secondarySubtitleText = "";

    // Secondary cue, drawn above the primary one in the same overlay.
    public string SecondarySubtitleText
    {
        get => secondarySubtitleText;
        private set
        {
            if (secondarySubtitleText == value) return;
            secondarySubtitleText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SubtitleVisibility));
            OnPropertyChanged(nameof(SecondarySubtitleVisibility));
        }
    }

    public Visibility SubtitleVisibility => (Properties?.IsVideo == true && (SubtitleText.Length > 0 || SecondarySubtitleText.Length > 0)).ToVisibility();
    public Visibility SecondarySubtitleVisibility => (Properties?.IsVideo == true && SecondarySubtitleText.Length > 0).ToVisibility();

    public Visibility VideoVisibility => (HasMedia && (Properties?.IsVideo == true || UsesVisualisation)).ToVisibility();
    public Visibility ArtworkVisibility => (HasMedia && Properties?.IsVideo != true && (!UsesVisualisation || !VisualiserMode)).ToVisibility();
    public Visibility VisualiserBackdropVisibility => (HasMedia && Properties?.IsVideo != true && UsesVisualisation && !VisualiserMode).ToVisibility();
    public string PlayPauseGlyph => IsPlaying ? "\uE62E" : "\uF5B0";
    public bool CanControl => HasMedia && !IsBusy;
    public bool HasMultipleFiles => HasMedia && queue.HasMultiple;

    // Up Next / Album tabs only apply to music; video queues show a single list.
    public bool ShowQueueTabs => IsMusic;

    private bool queueAlbumTabSelected;
    public bool QueueAlbumTabSelected
    {
        get => queueAlbumTabSelected && ShowQueueTabs;
        set
        {
            if (queueAlbumTabSelected == value) return;
            queueAlbumTabSelected = value;
            OnPropertyChanged(nameof(QueueAlbumTabSelected));
            OnPropertyChanged(nameof(CanReorderQueue));
            OnPropertyChanged(nameof(QueueItemsSource));
            OnPropertyChanged(nameof(QueueEmptyVisible));
            OnPropertyChanged(nameof(QueueEmptyVisibility));
        }
    }

    public bool CanReorderQueue => !QueueAlbumTabSelected;
    public System.Collections.IEnumerable QueueItemsSource => QueueAlbumTabSelected ? QueueAlbumItems : QueueItems;
    public bool QueueEmptyVisible => QueueAlbumTabSelected && QueueAlbumItems.Count == 0;
    public Visibility QueueEmptyVisibility => QueueEmptyVisible.ToVisibility();

    public bool CanShuffle => CanControl && queue.HasMultiple;
    public bool HasPrevious => CanControl && queue.CanStepPrevious(RepeatsAll, IsShuffling);
    // A radio station is endless: Next moves it on to its next song rather than leaving it.
    public bool HasNext => CanControl && (IsContinuousItemPlaying || queue.CanStepNext(RepeatsAll, IsShuffling));

    private bool IsContinuousItemPlaying => playback is IContinuousPlayback { CanSkip: true };
    private bool SupportsVisualisation => playback is IVisualisationPlaybackService && Properties is { IsVideo: false }
        && !MediaSource.IsMidi(Properties.Path);
    private bool UsesVisualisation => SupportsVisualisation && EffectiveVisualisation != AudioVisualisation.AlbumArt;

    // Without the visualiser extension, every visualisation falls back to album art.
    public AudioVisualisation EffectiveVisualisation =>
        VisualiserExtensionLoaded ? Visualisation : AudioVisualisation.AlbumArt;
    public bool IsVisualisationActive => HasMedia && UsesVisualisation;
    public bool IsVisualising => HasMedia && UsesVisualisation && VisualiserMode;
    public bool IsImmersive => HasMedia && (Properties?.IsVideo == true || UsesVisualisation);
    public bool EffectiveTransparentVisualiserBackground => !VisualiserMode;
    public bool UsesDarkVisualiserOverlay => HasMedia && UsesVisualisation && VisualiserMode;
    public bool CanOpenFileLocation => HasMedia && queue.Count > 0
        && MediaSource.Allows(queue.Current, MediaActions.ShowInExplorer) && File.Exists(queue.Current);

    public bool CanShareCurrent => HasMedia && CanShareMedia(Properties?.Path);

    /// <summary>The playing item as a library entry, so it can get the same menu as its row in a list.</summary>
    public LibraryHubEntry? NowPlayingEntry() => HasMedia && Properties is { Path.Length: > 0 } properties
        ? new LibraryHubEntry
        {
            Title = properties.Title,
            Artist = properties.Artist,
            Album = properties.Album,
            Paths = new[] { properties.Path },
            IsVideo = properties.IsVideo,
        }
        : null;

    // Local file path for shell actions such as Open with; only meaningful when CanOpenFileLocation is true.
    public string CurrentFilePath => queue.Current;

    [RelayCommand]
    private void OpenFileLocation()
    {
        if (!CanOpenFileLocation) return;
        Guard(() => ShellLauncher.RevealInExplorer(queue.Current));
    }

    public Visibility VideoControlsVisibility => (HasMedia && Properties?.IsVideo == true).ToVisibility();
    public bool VisualiserExtensionLoaded => ExtensionRegistry.Handles(VisualiserRequests.Draw);

    public bool CanVisualise => CanControl && SupportsVisualisation && VisualiserExtensionLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(VisualiserBackdropVisibility))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(IsVisualisationActive))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    [NotifyPropertyChangedFor(nameof(EffectiveTransparentVisualiserBackground))]
    [NotifyPropertyChangedFor(nameof(UsesDarkVisualiserOverlay))]
    public partial bool VisualiserMode { get; set; }

    partial void OnVisualiserModeChanged(bool value)
    {
        if (restoringSettings) return;
        FrameRendererFacade.SetTransparentBackground(!value);
        PlayerSettingsStore.Instance.SaveVisualisation(Visualisation, value);
    }

    [RelayCommand]
    private void ToggleVisualiserMode() => VisualiserMode = !VisualiserMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(VisualiserBackdropVisibility))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(IsVisualisationActive))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    [NotifyPropertyChangedFor(nameof(UsesDarkVisualiserOverlay))]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    public partial AudioVisualisation Visualisation { get; set; }

    partial void OnVisualisationChanged(AudioVisualisation value)
    {
        if (!restoringSettings) PlayerSettingsStore.Instance.SaveVisualisation(value, VisualiserMode);
    }

    [RelayCommand]
    private Task ChangeVisualisationAsync(string option)
    {
        if (Enum.TryParse<AudioVisualisation>(option, out var selected) && Enum.IsDefined(selected))
            return SelectVisualisationAsync(selected);
        Error = Strings.Format("Vm_Unknown_Audio_Display.Text", option);
        return Task.CompletedTask;
    }

    public async Task SelectVisualisationAsync(AudioVisualisation selected)
    {
        if (selected == Visualisation) return;
        if (!Enum.IsDefined(selected)) throw new ArgumentOutOfRangeException(nameof(selected));
        if (!CanVisualise)
        {
            Visualisation = selected;
            return;
        }
        IsBusy = true;
        Error = "";
        VisualisationChanging?.Invoke(this, EventArgs.Empty);
        await Task.Delay(160);
        try
        {
            var state = playback.GetState();
            Properties = KeepLoadedDetails(await ((IVisualisationPlaybackService)playback).OpenAsync(Properties!.Path, selected,
                state.IsSeekable ? state.Position : 0, !state.IsPlaying));
            Visualisation = selected;
            if (!string.IsNullOrEmpty(Properties.ArtworkError)) Error = Properties.ArtworkError;
        }
        catch (Exception ex)
        {
            HasMedia = false;
            Properties = null;
            Report(ex);
        }
        finally
        {
            IsBusy = false;
            Refresh();
            VisualisationChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // Reopening the item on show (to change its visualiser) keeps what was learned after it first opened: a stream's
    // artwork and metadata load later, and the engine's reopen does not have them, so the cover would go blank.
    private MediaProperties KeepLoadedDetails(MediaProperties reopened)
    {
        if (Properties is not { } current || !string.Equals(current.Path, reopened.Path, StringComparison.OrdinalIgnoreCase))
            return reopened;
        var kept = reopened with { AlbumArt = reopened.AlbumArt ?? current.AlbumArt };
        return current.IsStream ? kept with { Title = current.Title, Artist = current.Artist, Album = current.Album } : kept;
    }

    // The imported external preset (.milk / .avs), or null when none is stored.
    public (string Name, string Extension)? CustomVisualiser { get; private set; }

    public bool HasCustomVisualiser => CustomVisualiser is not null;

    private void RefreshCustomVisualiser()
    {
        CustomVisualiser = FrameRendererFacade.PresetInfo();
        OnPropertyChanged(nameof(CustomVisualiser));
        OnPropertyChanged(nameof(HasCustomVisualiser));
    }

    [RelayCommand]
    private async Task AddCustomVisualiserAsync()
    {
        try
        {
            if (!await FrameRendererFacade.AddPresetAsync()) return;
        }
        catch (Exception ex)
        {
            await ErrorDialog.ShowAsync(null, ex);
            return;
        }
        RefreshCustomVisualiser();
        await SelectVisualisationAsync(AudioVisualisation.Custom);
    }

    [RelayCommand]
    private async Task SelectCustomVisualiserAsync()
    {
        if (!FrameRendererFacade.SelectPreset()) return;
        await SelectVisualisationAsync(AudioVisualisation.Custom);
    }

    // The visualiser extension raises this after choosing a preset, so the player switches to the custom view.
    private void OnShowVisualisationRequested() => Run(async () =>
    {
        if (Visualisation != AudioVisualisation.Custom)
            await SelectVisualisationAsync(AudioVisualisation.Custom);
        else
            Refresh();
    });

    public event EventHandler<bool>? WaitForDiscRequested;
    public event EventHandler<AudioCdDisc>? AudioCdOpened;
    private bool openingAudioCd;

    internal Task PlayDiscDriveAsync(bool dvd, string driveName) =>
        OpenAsync(new[] { DiscHelper.BuildDiscUri(dvd ? DiscHelper.DiscKind.Dvd : DiscHelper.DiscKind.AudioCd, driveName) });

    internal Task PlayDiscDriveAsync(DiscHelper.DiscKind kind, string driveName) =>
        OpenAsync(new[] { DiscHelper.BuildDiscUri(kind, driveName) });

    // Reads the audio CD and raises AudioCdOpened so the hub shows its album page.
    internal Task ShowAudioCdAsync(string driveName) => GuardAsync(async () =>
    {
        var disc = await AudioCdService.LoadAsync(driveName);
        if (disposed) return;
        AudioCdRegistry.Register(disc);
        AudioCdOpened?.Invoke(this, disc);
    }, ex => Error = Strings.Format("Cd_ReadFailed.Text", ex.Message));

    private async Task OpenDiscAsync(bool dvd)
    {
        if (dvd)
        {
            await OpenVideoDiscAsync();
            return;
        }
        if (disposed || openingAudioCd || IsBusy) return;
        openingAudioCd = true;
        Error = "";
        try
        {
            var drive = await Task.Run(() => DiscHelper.FindReadyDrive(false));
            if (drive is not null)
            {
                await ShowAudioCdAsync(drive.Name);
                return;
            }

            if (DiscHelper.GetOpticalDrives().Count > 0)
                WaitForDiscRequested?.Invoke(this, false);
            else
                Error = Strings.Get("Vm_No_Optical_Drive.Text");
        }
        finally { openingAudioCd = false; }
    }

    private async Task OpenVideoDiscAsync()
    {
        if (IsBusy) return;
        Error = "";
        var drive = DiscHelper.FindReadyDrive(true);
        if (drive != null)
        {
            var kind = DiscHelper.IsBluRay(drive) ? DiscHelper.DiscKind.BluRay : DiscHelper.DiscKind.Dvd;
            await GuardAsync(() => PlayDiscDriveAsync(kind, drive.Name));
            return;
        }

        if (DiscHelper.GetOpticalDrives().Count > 0)
            WaitForDiscRequested?.Invoke(this, true);
        else
            Error = Strings.Get("Vm_No_Optical_Drive.Text");
    }

    // Polls for a ready drive without blocking the UI thread. Returns the drive name, or null if none appeared.
    internal static Task<string?> FindReadyDriveNameAsync(bool dvd) =>
        Task.Run(() => DiscHelper.FindReadyDrive(dvd)?.Name);

    [RelayCommand]
    private Task OpenAudioCdAsync() => OpenDiscAsync(dvd: false);

    [RelayCommand]
    private Task OpenDvdAsync() => OpenDiscAsync(dvd: true);

    [RelayCommand]
    private async Task OpenFilesAsync()
    {
        if (IsBusy) return;
        await GuardAsync(async () =>
        {
            var selected = await picker.PickAsync();
            if (selected.Count > 0) await OpenAsync(selected);
        });
    }

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (disposed || IsBusy || isPickingFolder) return;
        isPickingFolder = true;
        Error = "";
        try
        {
            var selected = await folderPicker.PickAsync();
            if (!disposed && selected.Count > 0) await OpenAsync(selected);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Error = Strings.Format("Vm_Unable_Open_Folder.Text", ex.Message);
        }
        finally { isPickingFolder = false; }
    }

    // One list of library folders. The indexer decides media type by extension, so music and video folders are not split.
    public ObservableCollection<LibraryFolderItem> LibraryFolders { get; } =
        new(PlayerSettingsStore.Instance.LoadLibraryFolders().Select(path => new LibraryFolderItem(path)));

    // Summary shown on the single library locations expander: folders, then songs and videos in the index.
    public string LibrarySummary
    {
        get
        {
            var locations = AllLibraryFolders.Length;
            var items = LibraryIndexer.Items;
            var videos = items.Count(LibraryHubRules.IsVideo);
            var songs = items.Count - videos;
            return LibraryFolderHelper.GetLocationSummary(locations, songs, videos);
        }
    }

    private LibraryIndexer? libraryIndexer;

    public LibraryIndexer LibraryIndexer => libraryIndexer ??= CreateLibraryIndexer();

    private LibraryCatalog? libraryCatalog;

    public RiseHubCatalog? HubCatalog => (libraryCatalog ??= new LibraryCatalog(LibraryIndexer)).Current;

    private LibraryIndexer CreateLibraryIndexer()
    {
        var indexer = new LibraryIndexer(
            Path.Combine(ApplicationData.Current.LocalFolder.Path, "library-index.json"),
            MediaFormats.Extensions);
        indexer.IndexingFailed += OnLibraryIndexingFailed;
        return indexer;
    }

    private string[] AllLibraryFolders => LibraryFolders.Select(folder => folder.Path).ToArray();

    public async Task RefreshLibraryIndexAsync()
    {
        var folders = AllLibraryFolders;
        await GuardAsync(async () =>
        {
            await LibraryIndexer.RefreshAsync(folders);
            LibraryIndexer.StartWatching(folders);
        }, ex => Error = Strings.Format("Vm_Library_Index_Failed.Text", ex.Message));
    }

    private void OnLibraryIndexingFailed(object? sender, Exception ex) =>
        dispatcher.Enqueue(() => { if (!disposed) Error = Strings.Format("Vm_Library_Index_Failed.Text", ex.Message); });

    // Loads the saved index and only scans when there is none yet. After that, the folder watchers trigger rescans.
    public async Task EnsureLibraryIndexAsync()
    {
        var folders = AllLibraryFolders;
        await GuardAsync(async () =>
        {
            await LibraryIndexer.LoadAsync();
            if (LibraryIndexer.LastIndexed is null) await LibraryIndexer.RefreshAsync(folders);
            LibraryIndexer.StartWatching(folders);
        }, ex => Error = Strings.Format("Vm_Library_Index_Failed.Text", ex.Message));
    }

    public Task AddLibraryFolderAsync() => AddFolderAsync();

    public async Task AddLibraryFoldersAsync(IEnumerable<string> paths)
    {
        if (disposed) return;
        Error = "";
        try
        {
            await AddLibraryFoldersCoreAsync(paths);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Error = Strings.Format("Vm_Unable_Open_Folder.Text", ex.Message);
        }
    }

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (disposed || isPickingFolder) return;
        isPickingFolder = true;
        Error = "";
        try
        {
            var selected = await folderPicker.PickFolderPathAsync();
            if (disposed || string.IsNullOrWhiteSpace(selected)) return;
            await AddLibraryFoldersCoreAsync((string[])[selected]);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Error = Strings.Format("Vm_Unable_Open_Folder.Text", ex.Message);
        }
        finally { isPickingFolder = false; }
    }

    private async Task AddLibraryFoldersCoreAsync(IEnumerable<string> paths)
    {
        var added = false;
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) continue;
            if (LibraryFolders.Any(folder => folder.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) continue;
            LibraryFolders.Add(new LibraryFolderItem(path));
            added = true;
        }
        if (!added) return;
        SaveLibraryFolders();
        await RefreshLibraryIndexAsync();
    }

    [RelayCommand]
    private Task RemoveFolder(LibraryFolderItem? folder) => RemoveLibraryFolderAsync(folder);

    public async Task RemoveLibraryFolderAsync(LibraryFolderItem? folder)
    {
        if (folder is null) return;
        LibraryFolders.Remove(folder);
        SaveLibraryFolders();
        await RefreshLibraryIndexAsync();
    }

    private void SaveLibraryFolders() =>
        PlayerSettingsStore.Instance.SaveLibraryFolders(LibraryFolders.Select(folder => folder.Path).ToList());

    public Task<string?> PickFolderPathAsync() => folderPicker.PickFolderPathAsync();

    public Task RipAudioCdAsync(AudioCdDisc disc, string destinationFolder, Action<CdRipProgress> onProgress) =>
        CdRipper.RipAsync(disc, destinationFolder, new CdRipOptions(
            CdRipper.ParseFormat(PlayerSettingsStore.Instance.CdRipFormat), PlayerSettingsStore.Instance.CdRipBitrate), onProgress);

    public async Task OpenAsync(IEnumerable<string> paths, bool scanFolder = true)
    {
        if (disposed) return;
        if (IsBusy)
        {
            Error = Strings.Get("Vm_Another_File_Opening.Text");
            return;
        }
        var selected = paths.ToArray();
        if (selected.Length == 0)
        {
            Error = Strings.Get("Vm_No_Media_Supplied.Text");
            return;
        }
        if (!PlayerSettingsStore.Instance.StreamingEnabled &&
            selected.Any(path => streaming.IsCollectionLink(path) || MediaSource.IsOnline(path)))
        {
            Error = Strings.Get("Vm_Streaming_Disabled.Text");
            return;
        }
        var unsupported = selected.FirstOrDefault(path => !MediaSource.IsSupported(path));
        if (unsupported != null)
        {
            Error = Strings.Get("Vm_Unsupported_Source.Text");
            return;
        }
        try
        {
            selected = selected.Select(path => MediaSource.IsStream(path) ? MediaSource.ValidateStream(path) : path).ToArray();
        }
        catch (ArgumentException ex) { Report(ex); return; }
        CancelCollectionResolution();
        if (selected.Length == 1 && streaming.IsCollectionLink(selected[0]))
        {
            await OpenCollectionAsync(selected[0]);
            return;
        }
        if (selected.Length == 1 && DiscHelper.TryParseAudioCdUri(selected[0], out var cdDevice, out var cdTrack) && cdTrack is null)
        {
            try
            {
                var disc = await AudioCdService.LoadAsync(cdDevice, enrichOnline: false);
                if (disposed) return;
                AudioCdRegistry.Register(disc);
                selected = disc.Tracks.Select(track => track.Path).ToArray();
            }
            catch (Exception ex)
            {
                Error = Strings.Format("Cd_ReadFailed.Text", ex.Message);
                return;
            }
        }

        var scanFolderTarget = scanFolder
            && selected.Length == 1 && !MediaSource.IsStream(selected[0]) && !MediaSource.IsDisc(selected[0])
            ? selected[0]
            : null;
        var scanToken = ++folderScanVersion;
        queue.Replace(selected, 0);
        ApplyQueueReplacement();
        RebuildQueueItems();
        await OpenCurrentAsync();
        if (scanFolderTarget != null && !disposed)
            _ = ScanFolderInBackgroundAsync(scanFolderTarget, scanToken);
    }

    [RelayCommand]
    private async Task TogglePauseAsync()
    {
        if (!CanControl) return;
        await GuardAsync(async () => { await playback.TogglePauseAsync(); Refresh(); });
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        if (!CanControl) return;
        await GuardAsync(async () => { await playback.StopAsync(); Refresh(); });
    }

    [RelayCommand]
    private async Task PreviousAsync()
    {
        if (!HasPrevious) return;
        LastNavigationDirection = -1;
        queue.StepPrevious(RepeatsAll, IsShuffling);
        await OpenCurrentAsync();
    }

    [RelayCommand]
    private async Task NextAsync()
    {
        if (!HasNext) return;
        if (playback is IContinuousPlayback { CanSkip: true } continuous)
        {
            await continuous.SkipAsync();
            return;
        }
        LastNavigationDirection = 1;
        queue.StepNext(RepeatsAll, IsShuffling);
        await OpenCurrentAsync();
    }

    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

    public IReadOnlyList<string> QueuePaths => queue.Files;
    public int QueueIndex => queue.Index;
    public event EventHandler? QueueChanged;
    public event EventHandler? QueueShuffleChanging;

    public async Task SetQueuePathsAsync(IReadOnlyList<string> paths, int startIndex)
    {
        if (disposed || !queue.Replace(paths, startIndex)) return;
        CancelCollectionResolution();
        folderScanVersion++;
        ApplyQueueReplacement();
        await OpenCurrentAsync();
    }

    public void UpdateQueuePaths(IReadOnlyList<string> paths, int currentIndex)
    {
        if (disposed || !queue.Replace(paths, currentIndex)) return;
        folderScanVersion++;
        ApplyQueueReplacement();
        NotifyNavigation();
    }

    // Shared by both replacement paths: a single track cannot shuffle, and a shuffled list needs a new order.
    private void ApplyQueueReplacement()
    {
        IsShuffling = queue.RefreshShuffleAfterChange(IsShuffling);
        RebuildQueueItems();
    }

    // A music service link (an Apple Music album, playlist or song) joins the queue as the songs it holds.
    public void EnqueuePaths(IReadOnlyList<string> paths, bool playNext)
    {
        if (disposed || paths.Count == 0) return;
        if (paths.Any(streaming.IsCollectionLink))
        {
            Run(() => EnqueueLinksAsync(paths, playNext));
            return;
        }
        EnqueueResolvedPaths(paths, playNext);
    }

    private async Task EnqueueLinksAsync(IReadOnlyList<string> paths, bool playNext)
    {
        if (!PlayerSettingsStore.Instance.StreamingEnabled)
        {
            Error = Strings.Get("Vm_Streaming_Disabled.Text");
            return;
        }
        var expanded = new List<string>();
        IsBusy = true;
        try
        {
            foreach (var path in paths)
            {
                if (!streaming.IsCollectionLink(path))
                {
                    expanded.Add(path);
                    continue;
                }
                var collection = await streaming.ResolveCollectionAsync(path);
                if (collection.Error is not null)
                {
                    Error = collection.Error;
                    continue;
                }
                foreach (var track in collection.Tracks)
                {
                    if (await ResolvePlayableSafeAsync(track, CancellationToken.None) is not { } playable)
                    {
                        // A song that cannot be played is left out of its album; a video was asked for by itself,
                        // so it says why nothing was added.
                        if (track.IsVideo) Error = MusicVideoUnavailableMessage();
                        continue;
                    }
                    RegisterResolvedTrack(track, playable);
                    expanded.Add(playable);
                }
            }
        }
        finally
        {
            IsBusy = false;
        }
        if (!disposed && expanded.Count > 0) EnqueueResolvedPaths(expanded, playNext);
    }

    private void EnqueueResolvedPaths(IReadOnlyList<string> paths, bool playNext)
    {
        if (!HasMedia)
        {
            _ = SetQueuePathsAsync(paths, 0);
            return;
        }
        queue.Insert(playNext ? Math.Min(queue.Index + 1, queue.Count) : queue.Count, paths);
        queue.RefreshShuffleAfterChange(IsShuffling);
        RebuildQueueItems();
        NotifyNavigation();
    }

    public Task PlayQueueIndexAsync(int targetIndex)
    {
        if (targetIndex < 0 || targetIndex >= QueueItems.Count) return Task.CompletedTask;
        return PlayQueueItemAsync(QueueItems[targetIndex]);
    }

    public Task RemoveQueueIndexAsync(int targetIndex)
    {
        if (targetIndex < 0 || targetIndex >= QueueItems.Count) return Task.CompletedTask;
        return RemoveQueueItemAsync(QueueItems[targetIndex]);
    }

    // A queue row's play button starts that row when it is not the current track; otherwise it toggles pause.
    public void PlayOrTogglePauseQueueItem(QueueItem? item)
    {
        if (item is { IsCurrent: false })
        {
            PlayQueueItemCommand.Execute(item);
            return;
        }
        if (TogglePauseCommand.CanExecute(null)) TogglePauseCommand.Execute(null);
    }

    private static string PathOf(JsonElement? payload) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("path", out var path) ? path.GetString() ?? "" : "";

    private static string[]? PathsOf(JsonElement? payload) =>
        payload is { ValueKind: JsonValueKind.Object } p &&
        p.TryGetProperty("paths", out var arr) && arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray().Select(e => e.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).Cast<string>().ToArray()
            : null;

    private static JsonElement? Success() => JsonSerializer.SerializeToElement(new OperationResultPayload(true), AppJsonContext.Default.OperationResultPayload);

    private static JsonElement? Failure(string error) => JsonSerializer.SerializeToElement(new OperationResultPayload(false, error), AppJsonContext.Default.OperationResultPayload);

    // Lets an extension write a file that may be the one playing. Playback is stopped for the write and
    // reopened at the same position afterwards, so the file is not locked while it is saved.
    public async Task<JsonElement?> WriteWithPlaybackPausedAsync(string path, Func<Task<JsonElement?>> write)
    {
        var isPlayingFile = Properties != null && string.Equals(Properties.Path, path, StringComparison.OrdinalIgnoreCase);
        if (!isPlayingFile) return await RunWriteAsync(write);

        var state = playback.GetState();
        try
        {
            await playback.StopAsync();
            return await RunWriteAsync(write);
        }
        finally
        {
            await ReopenAfterWriteAsync(path, state);
        }
    }

    private static async Task<JsonElement?> RunWriteAsync(Func<Task<JsonElement?>> write)
    {
        try { return await write() ?? Success(); }
        catch (Exception ex) { return Failure(ex.Message); }
    }

    private async Task ReopenAfterWriteAsync(string path, PlaybackState state)
    {
        try
        {
            MediaProperties reloaded;
            if (playback is IVisualisationPlaybackService vis)
                reloaded = await vis.OpenAsync(path, EffectiveVisualisation, state.Position, !state.IsPlaying);
            else
            {
                reloaded = await playback.OpenAsync(path);
                if (state.Position > 0) playback.Seek(state.Position);
                if (!state.IsPlaying) await playback.TogglePauseAsync();
            }
            Properties = reloaded;
            IsPlaying = state.IsPlaying;
            PlayPauseText = state.IsPlaying ? Strings.Get("Vm_Pause.Text") : Strings.Get("Vm_Play.Text");
        }
        catch (Exception ex) { Report(ex); }
    }

    [RelayCommand]
    private void ToggleQueue()
    {
        ShowQueue = !ShowQueue;
        if (ShowQueue) { SetLyricsOpen(false); ShowSettingsPanel = false; }
    }

    [RelayCommand]
    private void ToggleSidebar()
    {
        if (!CanShowSidebar) return;
        SetLyricsOpen(!ShowLyrics);
        if (ShowLyrics) { ShowQueue = false; ShowSettingsPanel = false; }
    }

    // Keeps the lyrics extension in step with the panel. It creates its view the first time the panel opens.
    private void SetLyricsOpen(bool open)
    {
        ShowLyrics = open;
        RaiseSidebarVisibility(open);
    }

    // Queue, lyrics, and settings share the sidebar, so opening one closes the others.
    [ObservableProperty] public partial bool ShowSettingsPanel { get; set; }

    [RelayCommand]
    private void ToggleSettingsPanel()
    {
        ShowSettingsPanel = !ShowSettingsPanel;
        if (!ShowSettingsPanel) return;
        ShowQueue = false;
        SetLyricsOpen(false);
    }

    public long CurrentPositionMs => HasMedia && !IsBusy && !disposed ? playback.GetState().Position : 0;

    // Tells every extension whether the sidebar is open. Each extension decides what to render.
    public void RaiseSidebarVisibility(bool open)
    {
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(new OpenStatePayload(open), AppJsonContext.Default.OpenStatePayload);
        ExtensionRegistry.Broadcast(PlayerEvents.SidebarVisibility, payload);
    }

    [RelayCommand]
    private async Task PlayQueueItemAsync(QueueItem? item)
    {
        if (item == null || IsBusy || item.Index < 0 || item.Index >= queue.Count) return;
        if (item.Index == queue.Index)
        {
            await TogglePauseAsync();
            return;
        }
        queue.Index = item.Index;
        queue.RefreshShuffleAfterChange(IsShuffling);
        await OpenCurrentAsync();
    }

    [RelayCommand]
    private async Task RemoveQueueItemAsync(QueueItem? item)
    {
        if (item == null || IsBusy || item.Index < 0 || item.Index >= queue.Count) return;
        if (queue.Count == 1)
        {
            await CloseMediaAsync();
            return;
        }
        var removedCurrent = queue.RemoveAt(item.Index);
        IsShuffling = queue.RefreshShuffleAfterChange(IsShuffling);
        if (removedCurrent)
        {
            await OpenCurrentAsync();
            return;
        }
        RebuildQueueItems();
        NotifyNavigation();
    }

    private void MoveQueueItem(QueueItem? item, int offset)
    {
        if (item == null || IsBusy || item.Index < 0 || item.Index >= queue.Count) return;
        var to = item.Index + offset;
        if (to < 0 || to >= queue.Count) return;
        queue.Swap(item.Index, to);
        queue.RefreshShuffleAfterChange(IsShuffling);
        RebuildQueueItems();
        NotifyNavigation();
    }

    public void MoveQueueItemTo(int fromIndex, int toIndex)
    {
        if (IsBusy || fromIndex == toIndex || fromIndex < 0 || toIndex < 0 || fromIndex >= queue.Count || toIndex >= queue.Count) return;
        queue.Move(fromIndex, toIndex);
        queue.RefreshShuffleAfterChange(IsShuffling);
        RebuildQueueItems();
        NotifyNavigation();
    }

    [RelayCommand]
    private void MoveQueueItemUp(QueueItem? item) => MoveQueueItem(item, -1);

    [RelayCommand]
    private void MoveQueueItemDown(QueueItem? item) => MoveQueueItem(item, 1);

    [RelayCommand]
    private void OpenQueueItemFileLocation(QueueItem? item)
    {
        if (item == null || item.Index < 0 || item.Index >= queue.Count) return;
        var path = queue.Files[item.Index];
        if (MediaSource.IsStream(path) || MediaSource.IsDisc(path) || !File.Exists(path)) return;
        Guard(() => ShellLauncher.RevealInExplorer(path));
    }

    [RelayCommand]
    private async Task AddToQueueAsync()
    {
        if (IsBusy || disposed) return;
        try
        {
            var selected = await picker.PickAsync();
            if (selected.Count == 0) return;
            var valid = selected.Where(MediaSource.IsSupported).ToArray();
            if (valid.Length == 0) return;
            if (!HasMedia)
            {
                await OpenAsync(valid);
                return;
            }
            queue.Append(valid);
            queue.RefreshShuffleAfterChange(IsShuffling);
            RebuildQueueItems();
            NotifyNavigation();
            StatusMessage = Strings.Format("Vm_Added_To_Queue.Text", valid.Length);
        }
        catch (Exception ex) { Report(ex); }
    }

    [RelayCommand]
    private async Task CopySnapshot()
    {
        if (!CanSetVideoFit || !CanUseAdvanced) return;
        await GuardAsync(async () =>
        {
            if (!await snapshots.CopyToClipboardAsync()) return;
            StatusMessage = Strings.Get("Ui_Snapshot_Copied.Text");
        });
    }

    [RelayCommand]
    private async Task SaveSnapshotAs()
    {
        if (!CanSetVideoFit || !CanUseAdvanced) return;
        await GuardAsync(async () =>
        {
            var choices = new Dictionary<string, IReadOnlyList<string>>
            {
                ["PNG Image (Lossless)"] = new[] { ".png" },
                ["JPEG Image"] = new[] { ".jpg" },
                ["WebP Image"] = new[] { ".webp" }
            };
            var suggested = $"{Properties?.Title ?? "Snapshot"} {DateTime.Now:yyyyMMdd_HHmmss}";
            var path = await picker.PickSaveFileAsync(suggested, choices);
            if (path == null) return;
            var fmt = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            if (fmt is not ("png" or "jpg" or "webp")) fmt = "png";
            if (snapshots.CaptureToFile(path, fmt))
                StatusMessage = Strings.Format("Ui_Snapshot_Saved.Text", path);
        });
    }

    [RelayCommand]
    private void OpenMpvPluginsFolder() => MpvPluginStore.OpenFolder();

    [RelayCommand]
    private async Task AddMpvPlugin()
    {
        await GuardAsync(async () =>
        {
            var result = await MpvPluginStore.PickAndImportAsync(picker);
            if (result.Imported.Count > 0 && CanUseAdvanced)
            {
                UseAdvanced(service =>
                {
                    foreach (var script in result.Imported)
                        service.ExecuteCommand($"load-script \"{MpvCommandEscape.Quote(script)}\"");
                });
            }
            if (result.Rejected.Count > 0)
                Error = Strings.Format("Vm_Rejected_Plugins.Text", string.Join(", ", result.Rejected));
            if (result.Imported.Count > 0)
            {
                StatusMessage = Strings.Format("Vm_Loaded_Plugins.Text", result.Imported.Count);
                MpvPluginsChanged?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    public event EventHandler? MpvPluginsChanged;

    public bool CanShowSidebar => ExtensionRegistry.HasSidebar && IsMusic;

    // Installs a local package that the caller has already confirmed with the user.
    public bool InstallLocalExtension(string path)
    {
        var installed = false;
        Guard(() =>
        {
            var manifest = ExtensionStore.InstallLocalPackage(path);
            OnExtensionInstalled(manifest);
            installed = true;
        });
        return installed;
    }

    internal async Task<bool> InstallFromCatalogAsync(CatalogEntry entry)
    {
        var installed = false;
        await GuardAsync(async () =>
        {
            var manifest = await ExtensionStore.InstallFromCatalogAsync(entry);
            OnExtensionInstalled(manifest);
            installed = true;
        });
        return installed;
    }

    private void OnExtensionInstalled(ExtensionManifest manifest)
    {
        RaiseExtensionState();
        ReloadExtensionsAfterChangeInBackground();
        ExtensionLifecycle.RefreshShellMenuInBackground();
        ShowExtensionNotice(Strings.Format("Vm_Installed_Extension.Text", manifest.Name, manifest.Version), manifest.Glyph, ExtensionStore.CacheInstalledIcon(manifest.Id, manifest.Version));
    }

    public bool RemoveExtension(string id, string displayName)
    {
        var removed = false;
        Guard(() =>
        {
            var installedManifest = ExtensionStore.ListInstalled().FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            var glyph = installedManifest?.Glyph;
            var iconPath = installedManifest is null ? null : ExtensionStore.CacheInstalledIcon(installedManifest.Id, installedManifest.Version);
            var result = ExtensionStore.Uninstall(id);
            if (result == ExtensionStore.RemoveResult.NotFound) return;
            ExtensionLifecycle.ReleaseProvider(id);
            RaiseExtensionState();
            ExtensionLifecycle.RefreshShellMenuInBackground();
            ExtensionsReloaded?.Invoke();
            ShowExtensionNotice(result == ExtensionStore.RemoveResult.PendingRestart
                ? Strings.Format("Vm_Removed_Pending_Restart.Text", displayName)
                : Strings.Format("Vm_Removed.Text", displayName), glyph, iconPath);
            removed = true;
        });
        return removed;
    }

    // Shows an extension status message with that extension's own icon. A null or invalid glyph falls back to the default.
    private void ShowExtensionNotice(string message, string? glyphHex, string? iconPath)
    {
        StatusMessage = message;
        ExtensionNoticeGlyph = ExtensionManifest.ToGlyph(glyphHex) ?? "\uE42F";
        ExtensionNoticeIconPath = iconPath ?? "";
        IsExtensionNotice = true;
    }

    // Extension providers are swapped at runtime, so every value derived from them must notify its bindings.
    private void RaiseExtensionState()
    {
        OnPropertyChanged(nameof(CanShowSidebar));
        OnPropertyChanged(nameof(CanOpenProperties));
        OnPropertyChanged(nameof(VisualiserExtensionLoaded));
        RefreshCustomVisualiser();
        OnPropertyChanged(nameof(CanVisualise));
        OnPropertyChanged(nameof(EffectiveVisualisation));
        OnPropertyChanged(nameof(IsVisualisationActive));
        OnPropertyChanged(nameof(IsVisualising));
        OnPropertyChanged(nameof(IsImmersive));
        OnPropertyChanged(nameof(UsesDarkVisualiserOverlay));
        OnPropertyChanged(nameof(VideoVisibility));
        OnPropertyChanged(nameof(ArtworkVisibility));
        OnPropertyChanged(nameof(VisualiserBackdropVisibility));
    }

    internal void BroadcastCurrentMediaToExtensions()
    {
        if (!HasMedia || Properties is not { } props) return;
        if (ExtensionRegistry.HasSubscribers(PlayerEvents.CurrentMedia))
        {
            var currentMedia = System.Text.Json.JsonSerializer.SerializeToElement(
                new CurrentMediaPayload(
                    props.Path,
                    props.Title ?? "",
                    props.Artist ?? "",
                    props.Album ?? "",
                    props.IsVideo),
                AppJsonContext.Default.CurrentMediaPayload);
            ExtensionRegistry.Broadcast(PlayerEvents.CurrentMedia, currentMedia);
        }
        if (ExtensionRegistry.HasSubscribers(PlayerEvents.Position))
        {
            var state = playback.GetState();
            ExtensionRegistry.Broadcast(
                PlayerEvents.Position,
                System.Text.Json.JsonSerializer.SerializeToElement(
                    new PlaybackPositionPayload(state.Position, state.IsPlaying),
                    AppJsonContext.Default.PlaybackPositionPayload));
        }
    }

    // Reopens the current track in album-art mode. Extensions call this to clear a frame their visualiser left behind.
    private async Task OnReopenAsAlbumArtRequestedAsync()
    {
        Visualisation = AudioVisualisation.AlbumArt;
        if (Properties == null || !HasMedia) return;
        try
        {
            var state = playback.GetState();
            Properties = KeepLoadedDetails(await ((IVisualisationPlaybackService)playback).OpenAsync(Properties.Path, AudioVisualisation.AlbumArt,
                state.IsSeekable ? state.Position : 0, !state.IsPlaying));
        }
        catch (Exception ex) { Report(ex); }
        finally { Refresh(); RaiseExtensionState(); }
    }

    [RelayCommand]
    private Task LoadExternalSubtitleAsync() =>
        LoadExternalTrackAsync(MediaFormats.SubtitleExtensions, "sub-add", "Vm_Loaded_Subtitle.Text");

    [RelayCommand]
    private Task LoadExternalAudioAsync() =>
        LoadExternalTrackAsync(MediaFormats.AudioExtensions, "audio-add", "Vm_Loaded_Audio.Text");

    private async Task LoadExternalTrackAsync(IReadOnlyList<string> extensions, string mpvCommand, string loadedStatusKey)
    {
        if (!CanUseAdvanced || IsBusy) return;
        await GuardAsync(async () =>
        {
            var selected = await picker.PickFilesAsync(extensions);
            if (selected.Count == 0) return;
            var escaped = selected[0].Replace("\\", "\\\\").Replace("\"", "\\\"");
            UseAdvanced(service =>
            {
                service.ExecuteCommand($"{mpvCommand} \"{escaped}\" select");
                Refresh();
                StatusMessage = Strings.Format(loadedStatusKey, Path.GetFileName(selected[0]));
            });
        });
    }

    private async Task ClosePathsUnderRootAsync(string rootPath)
    {
        if (disposed || queue.Count == 0) return;

        var normalizedRoot = rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        static bool IsUnderRoot(string? path, string root) =>
            !string.IsNullOrWhiteSpace(path) &&
            path.StartsWith(root, StringComparison.OrdinalIgnoreCase);

        if (IsUnderRoot(queue.Current, normalizedRoot) || queue.Files.All(f => IsUnderRoot(f, normalizedRoot)))
        {
            await CloseMediaAsync();
            return;
        }

        var currentPath = queue.Current;
        var remaining = queue.Files.Where(f => !IsUnderRoot(f, normalizedRoot)).ToArray();
        if (remaining.Length == queue.Count) return;

        var newIndex = string.IsNullOrEmpty(currentPath) ? 0 : Math.Max(0, Array.IndexOf(remaining, currentPath));
        UpdateQueuePaths(remaining, newIndex);
        UpdateNextPath();
    }

    [RelayCommand]
    private async Task CloseMediaAsync()
    {
        if (IsBusy || disposed) return;
        IsBusy = true;
        try
        {
            await playback.StopAsync();
            CancelQueueTagLoading();
            CancelCollectionResolution();
            queue.Clear();
            remoteArtworkRequested.Clear();
            IsShuffling = false;
            HasMedia = false;
            Properties = null;
            ShowProperties = false;
            ShowQueue = false;
            Error = "";
            StatusMessage = "";
            RebuildQueueItems();
            NotifyNavigation();
        }
        catch (Exception ex) { Report(ex); }
        finally { IsBusy = false; }
    }

    // An engine that was switched away from can still report its last track; only the active engine moves the queue.
    private void OnPlaybackCompleted(object? sender, EventArgs args) => dispatcher.Enqueue(() =>
    {
        if (ReferenceEquals(sender, playback)) Run(AdvanceQueueAsync);
    });

    private void OnOverlapTrackAdvanced(object? sender, string path) => dispatcher.Enqueue(() =>
    {
        if (disposed || queue.Count == 0) return;
        var next = queue.NextIndex(RepeatsAll, IsShuffling);
        if (next < 0 || queue.Files[next] != path) return;
        queue.StepNext(RepeatsAll, IsShuffling);
        LastNavigationDirection = 1;
        SyncCurrentQueueItem();
        NotifyNavigation();
        UpdateNextPath();
        HasMedia = true;
        CanSetVolume = playback.CanSetVolume;
        if (playback is MpvPlaybackService mpvProps) _ = LoadCurrentPropertiesAsync(mpvProps, path);
        ExtendQueueIfRunningOut();
    });

    // Reads artwork and tags off the UI thread so a track change does not stall the controls.
    private async Task LoadCurrentPropertiesAsync(MpvPlaybackService mpvProps, string path)
    {
        var props = await Task.Run(() => mpvProps.CurrentProperties(path));
        dispatcher.Enqueue(() =>
        {
            if (disposed || !HasMedia || queue.Index < 0 || queue.Index >= queue.Count || queue.Current != path) return;
            Properties = props;
            BroadcastCurrentMediaToExtensions();
            RecentlyPlayedStore.Record(props);
            RefreshRecentlyPlayed();
        });
    }

    private void UpdateNextPath()
    {
        if (playback is not MpvPlaybackService mpv) return;
        var next = queue.PreloadIndex(RepeatMode, IsShuffling);
        var nextPath = next >= 0 ? queue.Files[next] : null;
        mpv.SetNextPath(nextPath);

        if (queue.Count > 1 && queue.Index > 0)
            mpv.PreloadTrack(queue.Files[queue.Index - 1]);

        if (!string.IsNullOrEmpty(nextPath) && MediaSource.IsStream(nextPath))
        {
            if (!streaming.TryGet(nextPath, out _)) _ = PreloadStreamMetadataAsync(nextPath);
            // Once the next track's stream is extracted it can be queued in mpv, so it plays on
            // without a gap and Next switches to it at once.
            if (MediaSource.IsYouTubeMusic(nextPath) && streaming.CachedDirectAudio(nextPath) is null)
                _ = QueueNextStreamWhenReadyAsync(mpv, nextPath);
        }

        // The track after next as well, so two quick skips in a row still start at once.
        if (!IsShuffling && next >= 0 && next + 1 < queue.Count && MediaSource.IsStream(queue.Files[next + 1]))
            _ = streaming.PreparePlaybackAsync(queue.Files[next + 1]);
    }

    private async Task QueueNextStreamWhenReadyAsync(MpvPlaybackService mpv, string path)
    {
        await streaming.PreparePlaybackAsync(path);
        dispatcher.Enqueue(() =>
        {
            if (disposed || streaming.CachedDirectAudio(path) is null) return;
            var next = queue.PreloadIndex(RepeatMode, IsShuffling);
            if (next >= 0 && string.Equals(queue.Files[next], path, StringComparison.Ordinal)) mpv.SetNextPath(path);
        });
    }

    private async Task PreloadStreamMetadataAsync(string path)
    {
        try
        {
            var info = await streaming.GetMetadataAsync(path).ConfigureAwait(false);
            if (info is null || disposed) return;
            streaming.Register(path, info);
            _ = await GetArtworkSafeAsync(path).ConfigureAwait(false);
        }
        catch { /* Preload is best-effort. */ }
    }

    private async Task AdvanceQueueAsync()
    {
        if (disposed || IsBusy || !HasMedia) return;
        try
        {
            Refresh();
            switch (queue.TrackEndAction(RepeatMode, IsShuffling))
            {
                case TrackEndAction.ReplayCurrent:
                    await OpenCurrentAsync();
                    break;
                case TrackEndAction.Advance:
                    await NextAsync();
                    break;
                default:
                    IsPlaying = false;
                    PlaybackEnded?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }
        catch (Exception ex) { Report(ex); }
    }

    public string QueuePosition => HasMedia ? $"{queue.Index + 1} of {queue.Count}" : "";

    public void Seek(double milliseconds)
    {
        if (!CanControl || !CanSeek) return;
        Guard(() => { playback.Seek((long)Math.Clamp(milliseconds, 0, Duration)); Refresh(); });
    }

    [RelayCommand]
    private void SeekBack() => SeekRelative(-SeekBackSeconds * 1000.0);

    [RelayCommand]
    private void SeekForward() => SeekRelative(SeekForwardSeconds * 1000.0);

    // Smaller step used while the transport button is held, so scanning stays controllable.
    private const int SeekHoldSeconds = 3;

    [RelayCommand]
    private void SeekHoldBack() => SeekRelative(-SeekHoldSeconds * 1000.0);

    [RelayCommand]
    private void SeekHoldForward() => SeekRelative(SeekHoldSeconds * 1000.0);

    private bool showRemainingTime;

    [RelayCommand]
    private void ToggleTimeDisplay()
    {
        showRemainingTime = !showRemainingTime;
        Refresh();
    }

    public void SeekByArrow(bool forward) => SeekRelative((forward ? SeekForwardSeconds : -SeekBackSeconds) * 1000.0);

    /// <summary>
    /// Routes a keyboard shortcut that does not depend on page focus or overlays.
    /// Returns true when the shortcut was handled.
    /// </summary>
    public bool TryHandleShortcut(VirtualKey key, bool ctrl, bool shift)
    {
        if (!ctrl && !shift)
        {
            switch (key)
            {
                case VirtualKey.F or VirtualKey.F11 when CanFullScreen:
                    ToggleFullScreenCommand.Execute(null);
                    return true;
                case VirtualKey.P when HasMedia:
                    TogglePauseCommand.Execute(null);
                    return true;
                case VirtualKey.S when Properties?.IsVideo == true:
                    SaveSnapshotAsCommand.Execute(null);
                    return true;
                case VirtualKey.R when IsSphericalVideo:
                    ResetSphericalView();
                    return true;
            }
        }
        if (!ctrl && shift)
        {
            switch (key)
            {
                case VirtualKey.P when HasMedia:
                    PreviousCommand.Execute(null);
                    return true;
                case VirtualKey.N when HasMedia:
                    NextCommand.Execute(null);
                    return true;
                case VirtualKey.S when Properties?.IsVideo == true:
                    SaveSnapshotAsCommand.Execute(null);
                    return true;
            }
        }
        if (!ctrl) return false;
        if (shift)
        {
            switch (key)
            {
                case VirtualKey.E when IsEqualiserInstalled && HasMedia:
                    OpenEqualiserCommand.Execute(null);
                    return true;
                case VirtualKey.R when Properties?.IsVideo == true:
                    RunAdvancedActionCommand.Execute(AdvancedPlaybackActions.All.First(a => a.Label == "Action_Rotate_Clockwise"));
                    return true;
                case VirtualKey.Z when CanSetVideoFit:
                    ToggleVideoFitCommand.Execute(null);
                    return true;
            }
            return false;
        }
        switch (key)
        {
            case VirtualKey.O when CanOpenSource:
                OpenFilesCommand.Execute(null);
                return true;
            case VirtualKey.Q when HasMultipleFiles:
                ToggleQueueCommand.Execute(null);
                return true;
            case VirtualKey.P when HasMedia:
                TogglePauseCommand.Execute(null);
                return true;
            case VirtualKey.S when CanShuffle:
                ToggleShuffleCommand.Execute(null);
                return true;
            case VirtualKey.R when CanRepeat:
                ToggleRepeatCommand.Execute(null);
                return true;
            default:
                return false;
        }
    }

    private void SeekRelative(double deltaMilliseconds)
    {
        if (!CanControl || !CanSeek) return;
        var state = playback.GetState();
        Seek(state.Position + deltaMilliseconds);
    }

    public void SeekToChapterAt(double timeMs)
    {
        if (!CanControl || !CanSeek) return;
        Seek(timeMs);
    }

    public void SeekToChapter(int direction)
    {
        if (!CanControl || !CanSeek || ChapterPositions.Length == 0 || Duration <= 0) return;
        var position = playback.GetState().Position;
        var times = ChapterPositions.Select(ratio => ratio * Duration).ToArray();
        var candidates = direction > 0
            ? times.Where(time => time > position + 1000)
            : times.Where(time => time < position - 1000);
        var hasTarget = candidates.Any();
        if (!hasTarget) return;
        var target = direction > 0 ? candidates.Min() : candidates.Max();
        Seek(target);
    }

    public event EventHandler? TransportStateChanged;

    public async Task HandleTransportCommandAsync(TransportCommand command)
    {
        switch (command)
        {
            case TransportCommand.Play:
                if (!IsPlaying) await TogglePauseAsync();
                break;
            case TransportCommand.Pause:
                if (IsPlaying) await TogglePauseAsync();
                break;
            case TransportCommand.Stop:
                await StopAsync();
                break;
            case TransportCommand.Next:
                await NextAsync();
                break;
            case TransportCommand.Previous:
                await PreviousAsync();
                break;
        }
    }

    private long lastBroadcastPositionMs = -1;
    private bool lastBroadcastPlaying;
    private long lastFormattedPosSec = -1;
    private long lastFormattedDurSec = -1;
    private bool lastFormattedRemaining;

    public void Refresh()
    {
        if (!HasMedia || IsBusy || disposed) return;
        try
        {
            var state = playback.GetState();
            var playingChanged = IsPlaying != state.IsPlaying;
            var positionChanged = state.Position != lastBroadcastPositionMs;

            if (ExtensionRegistry.HasSubscribers(PlayerEvents.Position) && (positionChanged || state.IsPlaying != lastBroadcastPlaying))
            {
                lastBroadcastPositionMs = state.Position;
                lastBroadcastPlaying = state.IsPlaying;
                ExtensionRegistry.Broadcast(PlayerEvents.Position, System.Text.Json.JsonSerializer.SerializeToElement(new PlaybackPositionPayload(state.Position, state.IsPlaying), AppJsonContext.Default.PlaybackPositionPayload));
            }

            IsPlaying = state.IsPlaying;
            if (playingChanged)
            {
                PlayPauseText = state.IsPlaying ? Strings.Get("Vm_Pause.Text") : Strings.Get("Vm_Play.Text");
                TransportStateChanged?.Invoke(this, EventArgs.Empty);
            }
            CanSeek = state.IsSeekable;
            var slowRefreshDue = System.Diagnostics.Stopwatch.GetElapsedTime(lastSlowRefresh) >= TimeSpan.FromMilliseconds(1500);
            if (pendingAutoResumeMs > 0 && state.IsSeekable && state.Duration > 0)
            {
                var target = pendingAutoResumeMs;
                pendingAutoResumeMs = 0;
                playback.Seek(Math.Min(target, state.Duration));
                state = playback.GetState();
                positionChanged = true;
            }
            Duration = Math.Max(1, state.Duration);
            if ((state.IsPlaying || positionChanged) && state.IsSeekable && state.Duration > 0 && !MediaSource.IsDisc(queue.Current))
                ResumeStore.Update(queue.Current, state.Position, state.Duration);
            Position = Math.Clamp(state.Position, 0, Duration);

            var posSec = state.Position / 1000;
            var durSec = state.Duration / 1000;
            if (posSec != lastFormattedPosSec || durSec != lastFormattedDurSec || showRemainingTime != lastFormattedRemaining)
            {
                lastFormattedPosSec = posSec;
                lastFormattedDurSec = durSec;
                lastFormattedRemaining = showRemainingTime;

                var hasFiniteLength = state.Duration > 0 && (state.IsSeekable || Properties?.IsStream != true);
                CurrentTimeText = PlaybackTiming.FormatTime(state.Position);
                TotalTimeText = hasFiniteLength ? PlaybackTiming.FormatTime(state.Duration) : Strings.Get("Vm_Live.Text");
                RemainingTimeText = state.Duration > 0 ? "-" + PlaybackTiming.FormatTime(Math.Max(0, state.Duration - state.Position)) : CurrentTimeText;
                var remainingTime = showRemainingTime && state.Duration > 0 ? RemainingTimeText : CurrentTimeText;
                LeftTimeText = remainingTime;
                Elapsed = hasFiniteLength
                    ? $"{remainingTime} / {TotalTimeText}"
                    : $"{CurrentTimeText} / {Strings.Get("Vm_Streaming.Text")}";
            }
            if (playback is IAdvancedPlaybackService advanced)
            {
                if (slowRefreshDue)
                {
                    AvailableFeatures = advanced.GetAvailableFeatures();
                    if (System.Diagnostics.Stopwatch.GetElapsedTime(lastEqualiserPoll) >= TimeSpan.FromMilliseconds(1500))
                    {
                        lastEqualiserPoll = System.Diagnostics.Stopwatch.GetTimestamp();
                        var eqState = EqualiserBridge.ReadState();
                        if (eqState.Revision != 0 && eqState.Revision != lastEqualiserRevision)
                        {
                            lastEqualiserRevision = eqState.Revision;
                            if (Enum.TryParse<SoundProfile>(eqState.Profile, out var syncedProfile) && Enum.IsDefined(syncedProfile))
                                SoundProfile = syncedProfile;
                            if (CanUseAdvanced) advanced.WriteProperty("af", EqualiserBridge.BuildMpvFilter(eqState));
                        }
                    }
                }
                if (CanUseAdvanced && (state.IsPlaying || slowRefreshDue))
                {
                    if (Properties?.IsVideo == true)
                    {
                        SubtitleText = ReadOptionalProperty(advanced, "sub-text").Trim();
                        SecondarySubtitleText = ReadOptionalProperty(advanced, "secondary-sub-text").Trim();
                    }
                    else
                    {
                        SubtitleText = "";
                        SecondarySubtitleText = "";
                    }
                    IsMuted = MpvValues.IsEnabled(advanced.ReadProperty("mute"));
                    if (double.TryParse(advanced.ReadProperty("speed"), NumberStyles.Float, CultureInfo.InvariantCulture, out var spd))
                        PlaybackSpeed = spd;
                    IsPitchPreserved = MpvValues.IsEnabled(advanced.ReadProperty("audio-pitch-correction"));
                    if (slowRefreshDue && playback is IPlaybackTrackService trackService)
                    {
                        var tracks = trackService.GetTracks();
                        var audio = tracks.Where(track => track.Type == PlaybackTrackType.Audio).ToArray();
                        var subtitles = tracks.Where(track => track.Type == PlaybackTrackType.Subtitle).ToArray();
                        if (!AudioTracks.SequenceEqual(audio)) AudioTracks = audio;
                        var videos = tracks.Where(track => track.Type == PlaybackTrackType.Video)
                            .OrderByDescending(t => t.Height).ThenByDescending(t => t.Bitrate).ToArray();
                        if (!SubtitleTracks.SequenceEqual(subtitles)) SubtitleTracks = subtitles;
                        if (!VideoTracks.SequenceEqual(videos)) VideoTracks = videos;
                    }
                }
            }
            if (slowRefreshDue) lastSlowRefresh = System.Diagnostics.Stopwatch.GetTimestamp();
            if (CanSetVolume) SetProperty(ref volume, playback.Volume, nameof(Volume));
            if (!chaptersLoaded && playback is IAdvancedPlaybackService chapterService && Duration > 1)
            {
                chaptersLoaded = true;
                var chapters = ReadChapters(chapterService, Duration);
                Chapters = chapters;
                UpdateCurrentChapter(Position);
                ChapterPositions = PlaybackTiming.ChapterFractions(chapters, Duration);
            }
            if (slowRefreshDue || !slowMetadataInitialized)
            {
                slowMetadataInitialized = true;
                if (playback is IAdvancedPlaybackService aspectService && Properties?.IsVideo == true)
                    VideoAspect = ReadVideoAspect(aspectService);
                else
                    VideoAspect = 0;
            }
        }
        catch (Exception ex) { Report(ex); }
    }

    // Display aspect of the decoded video (rotation and pixel aspect applied); 0 when unknown.
    private static double ReadVideoAspect(IAdvancedPlaybackService service)
    {
        return VideoAspectRules.Resolve(
            MpvValues.ParsePositive(service.ReadProperty("dwidth")),
            MpvValues.ParsePositive(service.ReadProperty("dheight")),
            MpvValues.ParsePositive(service.ReadProperty("video-out-params/rotate")),
            MpvValues.ParsePositive(service.ReadProperty("video-params/aspect")));
    }

    private void OnVideoSizeChanged(object? sender, (int Width, int Height) size) =>
        dispatcher.Enqueue(() =>
        {
            if (Properties?.IsVideo == true) VideoSizeReady?.Invoke(this, new VideoSize(size.Width, size.Height));
        });

    // True when the video's aspect matches the area, so no letterbox or pillarbox bars show.
    public bool VideoFitsArea(double areaWidth, double areaHeight) =>
        PlaybackTiming.VideoFitsArea(VideoAspect, areaWidth, areaHeight);

    private static List<ChapterItem> ReadChapters(IAdvancedPlaybackService service, double duration)
    {
        var chapters = new List<ChapterItem>();
        if (!double.TryParse(service.ReadProperty("chapter-list/count"), NumberStyles.Float, CultureInfo.InvariantCulture, out var count) || count < 1)
            return chapters;
        for (var i = 0; i < count; i++)
        {
            if (!double.TryParse(service.ReadProperty($"chapter-list/{i}/time"), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)) continue;
            var title = service.ReadProperty($"chapter-list/{i}/title");
            if (string.IsNullOrWhiteSpace(title)) title = $"Chapter {i + 1}";
            chapters.Add(new ChapterItem(title, seconds * 1000));
        }
        return PlaybackTiming.WithEnds(chapters, duration * 1000);
    }

    partial void OnPropertiesChanged(MediaProperties? value)
    {
        AccentColourService.UpdateFromMedia(value);
        UpdateAnimatedArtwork(value);
        AudioTracks = Array.Empty<PlaybackTrack>();
        SubtitleTracks = Array.Empty<PlaybackTrack>();
        SecondarySubtitleText = "";
        VideoTracks = Array.Empty<PlaybackTrack>();
        IsMuted = false;
        AspectOverride = "-1";
        chaptersLoaded = false;
        slowMetadataInitialized = false;
        ChapterPositions = Array.Empty<double>();
        Chapters = Array.Empty<ChapterItem>();
        CurrentChapter = null;
        AvailableFeatures = PlaybackRequirement.None;
        SphericalViewState = SphericalView.Default;
        OnPropertyChanged(nameof(IsSphericalVideo));
        if (playback is MpvPlaybackService mpv) mpv.SetSphericalView(IsSphericalVideo, SphericalViewState);
        VisualiserPalette.Apply(value?.AlbumArt);
        OnPropertyChanged(nameof(AlbumArtVisibility));
    }

    public Visibility AlbumArtVisibility => Properties?.AlbumArt is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<RecentlyPlayedItem> RecentlyPlayed { get; private set; } = Array.Empty<RecentlyPlayedItem>();

    public bool HasRecentlyPlayed => RecentlyPlayed.Count > 0;

    ICommand IContentHubHost.OpenFilesCommand => OpenFilesCommand;
    ICommand IContentHubHost.OpenFolderCommand => OpenFolderCommand;
    ICommand IContentHubHost.RequestStreamCommand => RequestStreamCommand;
    ICommand IContentHubHost.OpenAudioCdCommand => OpenAudioCdCommand;
    ICommand IContentHubHost.OpenDvdCommand => OpenDvdCommand;
    ICommand IContentHubHost.AddFolderCommand => AddFolderCommand;

    // Share sheets must be owned by the window the user is in, which may be the hub rather than the shell.
    public IntPtr OwnerWindowHandle { get; set; } = App.CurrentWindowHandle;

    public bool CanOpenProperties => ExtensionRegistry.CanOpenProperties;

    public async Task OpenPropertiesAsync(string path) => await ExtensionRegistry.OpenPropertiesForPathAsync(path);

    public Task ShareFilesAsync(IReadOnlyList<string> paths, string title) => ShareService.ShareFilesAsync(OwnerWindowHandle, paths, title);

    public Task ShareTextAsync(string text, string title) => ShareService.ShareTextAsync(OwnerWindowHandle, text, title);

    /// <summary>True when <see cref="ShareMediaAsync"/> has something to share for this item.</summary>
    public static bool CanShareMedia(string? path) => MediaSource.Allows(path, MediaActions.ShareInfo);

    /// <summary>
    /// Shares one playing or queued item: the file itself when it is on this PC, otherwise its title and artist with
    /// a link anyone can open (<see cref="MediaSource.PublicLinkFor"/>).
    /// </summary>
    public Task ShareMediaAsync(string path, string title, string artist)
    {
        if (MediaSource.Allows(path, MediaActions.ShareFile) && File.Exists(path)) return ShareFilesAsync(new[] { path }, title);
        if (!CanShareMedia(path)) return Task.CompletedTask;
        var info = string.IsNullOrWhiteSpace(artist) ? title : Strings.Format("Share_SongInfo.Text", title, artist);
        var link = MediaSource.PublicLinkFor(path);
        return ShareTextAsync(link is null ? info : $"{info}\n{link}", title);
    }

    public Task<string?> FindAppleMusicArtistUrlAsync(string artistName) => ArtistCardArtwork.FindAppleMusicArtistUrlAsync(artistName);

    public Task<string?> FindAppleMusicAlbumUrlAsync(string albumTitle, string artistName) => ArtistCardArtwork.FindAppleMusicAlbumUrlAsync(albumTitle, artistName);

    public void RevealInExplorer(string path) => ShellLauncher.RevealInExplorer(path);

    public void OpenWithDialog(string path) => new WindowsMediaPropertyStorage(App.CurrentWindowHandle).OpenWithDialog(path);

    public void OpenConvert(string path) => ShellLauncher.OpenConvert(path);

    public void HideFiles(IEnumerable<string> paths) => ReportFailure(() => LibraryHiddenStore.Hide(paths), "Vm_Hide_Failed.Text");

    public void UnhideFiles(IEnumerable<string> paths) => ReportFailure(() => LibraryHiddenStore.Unhide(paths), "Vm_Unhide_Failed.Text");

    private void ReportFailure(Action action, string messageKey)
    {
        try { action(); }
        catch (Exception ex) { Error = Strings.Format(messageKey, ex.Message); }
    }

    // Sends files to the Recycle Bin and returns those that could not go there, so the caller can confirm a permanent delete.
    public async Task<IReadOnlyList<string>> MoveFilesToBinAsync(IEnumerable<string> paths)
    {
        var list = paths.ToArray();
        IReadOnlyList<string> blocked = [];
        await GuardAsync(async () =>
        {
            blocked = await Task.Run(() => RecycleBin.MoveToBin(list));
            LibraryHiddenStore.Unhide(list.Except(blocked, StringComparer.OrdinalIgnoreCase));
            await RefreshLibraryIndexAsync();
        }, ex => Error = Strings.Format("Vm_Delete_Failed.Text", ex.Message));
        return blocked;
    }

    public Task DeletePermanentlyAsync(IEnumerable<string> paths) => GuardAsync(async () =>
    {
        var list = paths.ToArray();
        await Task.Run(() =>
        {
            foreach (var path in list) File.Delete(path);
        });
        LibraryHiddenStore.Unhide(list);
        await RefreshLibraryIndexAsync();
    }, ex => Error = Strings.Format("Vm_Delete_Failed.Text", ex.Message));

    public void RefreshRecentlyPlayed()
    {
        var hidden = LibraryHiddenStore.Paths;
        RecentlyPlayed = RecentlyPlayedStore.Load().Where(item => !hidden.Contains(item.Path)).ToArray();
        OnPropertyChanged(nameof(RecentlyPlayed));
        OnPropertyChanged(nameof(HasRecentlyPlayed));
    }

    public void ClearRecentlyPlayed()
    {
        RecentlyPlayedStore.Clear();
        RefreshRecentlyPlayed();
    }

    public void RemoveRecentlyPlayed(RecentlyPlayedItem item)
    {
        RecentlyPlayedStore.Remove(item);
        RefreshRecentlyPlayed();
    }

    public IReadOnlyList<SavedPlaylist> SavedPlaylists => PlaylistStore.Load();

    public event Action? SavedPlaylistsChanged
    {
        add => PlaylistStore.Changed += value;
        remove => PlaylistStore.Changed -= value;
    }

    public async Task<string?> PickPlaylistToImportAsync()
    {
        var paths = await picker.PickFilesAsync(PlaylistFormats.Extensions);
        return paths.Count == 0 ? null : paths[0];
    }

    public Task<string?> PickPlaylistSaveLocationAsync(string suggestedName) =>
        picker.PickSaveFileAsync(suggestedName, PlaylistSaveChoices);

    public async Task<string?> PickPlaylistCoverAsync()
    {
        var paths = await picker.PickFilesAsync(new[] { ".jpg", ".jpeg", ".png", ".bmp", ".webp" });
        return paths.Count > 0 ? paths[0] : null;
    }

    public async Task<SavedPlaylist?> SetPlaylistCoverAsync(SavedPlaylist playlist, string? sourcePath)
    {
        SavedPlaylist? updated = null;
        await GuardAsync(async () =>
        {
            updated = await Task.Run(() => PlaylistStore.SetCover(playlist, sourcePath));
        }, ex => Error = Strings.Format("Vm_Playlist_Edit_Failed.Text", ex.Message));
        return updated;
    }

    public async Task<SavedPlaylist?> SetPlaylistDescriptionAsync(SavedPlaylist playlist, string? description)
    {
        SavedPlaylist? updated = null;
        await GuardAsync(async () =>
        {
            updated = await Task.Run(() => PlaylistStore.SetDescription(playlist, description));
            // XSPF files carry the description too, so keep an imported XSPF file in step with the saved value.
            if (updated is not null && Playlists.PlaylistFormats.FromPath(updated.FilePath) == Playlists.PlaylistFormat.Xspf)
            {
                var entries = PlaylistParser.Parse(updated.FilePath);
                PlaylistWriter.Write(updated.FilePath, entries, updated.Description);
            }
        }, ex => Error = Strings.Format("Vm_Playlist_Edit_Failed.Text", ex.Message));
        return updated;
    }

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> PlaylistSaveChoices = new Dictionary<string, IReadOnlyList<string>>
    {
        ["M3U8 Playlist"] = new[] { ".m3u8" },
        ["M3U Playlist"] = new[] { ".m3u" },
        ["PLS Playlist"] = new[] { ".pls" },
        ["XSPF Playlist"] = new[] { ".xspf" },
    };

    // Creates a playlist file in the library's playlist folder and saves a reference to it.
    public async Task<SavedPlaylist?> CreatePlaylistAsync(string name, IEnumerable<string> paths)
    {
        SavedPlaylist? created = null;
        var snapshot = paths.ToArray();
        await GuardAsync(async () =>
        {
            var file = Path.Combine(PlaylistStore.FolderPath, $"{PlaylistStore.SafeFileName(name)}.m3u8");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(PlaylistStore.FolderPath);
                PlaylistWriter.Write(file, snapshot);
            });
            created = new SavedPlaylist(name, file);
            PlaylistStore.Add(created);
        }, ex => Error = Strings.Format("Vm_Playlist_Export_Failed.Text", ex.Message));
        return created;
    }

    // Appends tracks to an existing playlist file, skipping tracks it already contains.
    public Task AddPathsToPlaylistAsync(SavedPlaylist playlist, IEnumerable<string> paths)
    {
        var additions = paths.ToArray();
        return GuardAsync(() => Task.Run(() =>
        {
            var existing = PlaylistParser.Parse(playlist.FilePath);
            var merged = existing.Concat(additions.Where(p => !existing.Contains(p, StringComparer.OrdinalIgnoreCase))).ToArray();
            PlaylistWriter.Write(playlist.FilePath, merged, playlist.Description);
        }), ex => Error = Strings.Format("Vm_Playlist_Export_Failed.Text", ex.Message));
    }

    // Parses the file first so an unreadable or empty playlist is rejected before it is saved.
    public async Task<SavedPlaylist?> ImportPlaylistAsync(string playlistPath)
    {
        SavedPlaylist? imported = null;
        await GuardAsync(async () =>
        {
            var entries = await Task.Run(() => PlaylistParser.Parse(playlistPath));
            if (entries.Count == 0)
            {
                Error = Strings.Get("Vm_Playlist_Empty.Text");
                return;
            }
            imported = new SavedPlaylist(Path.GetFileNameWithoutExtension(playlistPath), playlistPath,
                Description: PlaylistParser.TryReadDescription(playlistPath));
            PlaylistStore.Add(imported);
        }, ex => Error = Strings.Format("Vm_Playlist_Import_Failed.Text", ex.Message));
        return imported;
    }

    public async Task<IReadOnlyList<string>> LoadPlaylistEntriesAsync(SavedPlaylist playlist)
    {
        IReadOnlyList<string> entries = [];
        await GuardAsync(async () => entries = await Task.Run(() => PlaylistParser.Parse(playlist.FilePath)),
            ex => Error = Strings.Format("Vm_Playlist_Import_Failed.Text", ex.Message));
        return entries;
    }

    // Counts each playlist's tracks and sums their runtime from the library index. Files are read off the UI thread.
    public async Task<IReadOnlyList<PlaylistSummary>> LoadPlaylistSummariesAsync()
    {
        var playlists = SavedPlaylists;
        var durations = LibraryIndexer.Items
            .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Duration, StringComparer.OrdinalIgnoreCase);
        var summaries = new List<PlaylistSummary>(playlists.Count);
        foreach (var playlist in playlists)
        {
            var entries = await LoadPlaylistEntriesAsync(playlist);
            var duration = TimeSpan.FromTicks(entries.Sum(path => durations.TryGetValue(path, out var d) ? d.Ticks : 0));
            summaries.Add(new PlaylistSummary(playlist, entries.Count, duration));
        }
        return summaries;
    }

    // Removes only the saved reference. The playlist file stays on disk.
    public void RemoveSavedPlaylist(SavedPlaylist playlist) => ReportFailure(() => PlaylistStore.Remove(playlist), "Vm_Playlist_Remove_Failed.Text");

    public void RenameSavedPlaylist(SavedPlaylist playlist, string name) => ReportFailure(() => PlaylistStore.Rename(playlist, name), "Vm_Playlist_Rename_Failed.Text");

    // Writes a copy of the playlist's entries to a new file. The format follows the chosen extension.
    public Task ExportPlaylistAsync(SavedPlaylist playlist, string destinationPath)
    {
        return GuardAsync(async () =>
        {
            var entries = await Task.Run(() => PlaylistParser.Parse(playlist.FilePath));
            await Task.Run(() => PlaylistWriter.Write(destinationPath, entries, playlist.Description));
        }, ex => Error = Strings.Format("Vm_Playlist_Export_Failed.Text", ex.Message));
    }

    // Moves one entry by offset (-1 up, +1 down) and rewrites the file. Out-of-range moves are ignored.
    public Task MovePlaylistEntryAsync(SavedPlaylist playlist, int index, int offset)
    {
        return EditPlaylistEntriesAsync(playlist, entries =>
        {
            var target = index + offset;
            if (index < 0 || index >= entries.Count || target < 0 || target >= entries.Count) return;
            (entries[index], entries[target]) = (entries[target], entries[index]);
        });
    }

    public Task RemovePlaylistEntryAsync(SavedPlaylist playlist, int index)
    {
        return EditPlaylistEntriesAsync(playlist, entries =>
        {
            if (index >= 0 && index < entries.Count) entries.RemoveAt(index);
        });
    }

    private Task EditPlaylistEntriesAsync(SavedPlaylist playlist, Action<List<string>> edit)
    {
        return GuardAsync(async () =>
        {
            var entries = await Task.Run(() => PlaylistParser.Parse(playlist.FilePath).ToList());
            edit(entries);
            await Task.Run(() => PlaylistWriter.Write(playlist.FilePath, entries, playlist.Description));
        }, ex => Error = Strings.Format("Vm_Playlist_Edit_Failed.Text", ex.Message));
    }

    // Copies the queue on the UI thread so the background write never reads a queue that playback is changing.
    public Task ExportQueueAsync(string playlistPath)
    {
        var snapshot = queue.Files.ToArray();
        return GuardAsync(() => Task.Run(() => PlaylistWriter.Write(playlistPath, snapshot)),
            ex => Error = Strings.Format("Vm_Playlist_Export_Failed.Text", ex.Message));
    }

    public async Task OpenRecentAsync(RecentlyPlayedItem item)
    {
        if (!System.IO.File.Exists(item.Path))
        {
            Error = Strings.Format("Vm_Recent_Missing.Text", item.Title);
            RefreshRecentlyPlayed();
            return;
        }
        await OpenAsync(new[] { item.Path }, scanFolder: true);
    }

    private void NotifyNavigation()
    {
        OnPropertyChanged(nameof(HasMultipleFiles));
        OnPropertyChanged(nameof(HasPrevious));
        OnPropertyChanged(nameof(HasNext));
        OnPropertyChanged(nameof(CanShuffle));
        OnPropertyChanged(nameof(CanRepeat));
        OnPropertyChanged(nameof(QueuePosition));
    }

    private void OnPlaybackFailed(object? sender, string message) => dispatcher.Enqueue(() =>
    {
        if (!disposed && ReferenceEquals(sender, playback)) { Error = message; IsPlaying = false; PlayPauseText = Strings.Get("Vm_Play.Text"); }
    });

    private IEnumerable<IPlaybackService> Engines => streamingPlayback.Prepend(mediaPlayback);

    // Switches to the engine the item needs, stopping the other so two engines never play at once.
    private async Task UsePlaybackForAsync(string path)
    {
        var engine = streamingPlayback.FirstOrDefault(service => service.Plays(path)) ?? mediaPlayback;
        if (ReferenceEquals(engine, playback)) return;
        var previous = playback;
        playback = engine;
        // Volume and mute carry over to the engine that takes over before it opens anything, so the first moments of a
        // song are never at the other engine's level.
        if (engine.CanSetVolume)
            Guard(() =>
            {
                engine.Volume = Volume;
                engine.IsMuted = IsMuted;
            });
        await previous.StopAsync();
    }

    // Each album is looked up once; a later refresh of the same album's metadata keeps the art that is playing.
    private void UpdateAnimatedArtwork(MediaProperties? media)
    {
        var key = media is null || media.IsVideo || string.IsNullOrWhiteSpace(media.Album) || string.IsNullOrWhiteSpace(media.Artist)
            ? ""
            : $"{media.Artist.Trim()}\n{media.Album.Trim()}";
        if (string.Equals(key, animatedArtworkKey, StringComparison.OrdinalIgnoreCase)) return;
        animatedArtworkKey = key;
        animatedArtworkCts?.Cancel();
        animatedArtworkCts?.Dispose();
        animatedArtworkCts = null;
        AnimatedArtwork = null;
        if (media is null || key.Length == 0) return;

        var cts = animatedArtworkCts = new CancellationTokenSource();
        _ = FindAnimatedArtworkAsync(media.Album, media.Artist, key, cts.Token);
    }

    private async Task FindAnimatedArtworkAsync(string album, string artist, string key, CancellationToken cancellationToken)
    {
        try
        {
            var video = await animatedArtworkSource.FindAsync(album, artist, cancellationToken);
            dispatcher.Enqueue(() =>
            {
                if (!disposed && key == animatedArtworkKey) AnimatedArtwork = video;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.Text.Json.JsonException or InvalidOperationException)
        {
            Debug.WriteLine(ex);
        }
    }

    private void Report(Exception ex)
    {
        Debug.WriteLine(ex);
        Error = ex.Message;
    }

    // Runs an extension menu request and shows any failure in the error banner rather than crashing the app.
    internal void RunExtensionRequest(Func<Task> action) => Run(action);

    // Fire-and-forget entry point for UI handlers. Failures go to the error banner instead of an unobserved task.
    public void Run(Func<Task> action) => _ = GuardAsync(action);

    // Runs an action, routing any failure to the error banner (or the given handler) instead of throwing into the UI.
    private void Guard(Action action, Action<Exception>? onFailure = null)
    {
        try { action(); }
        catch (Exception ex) { Fail(ex, onFailure); }
    }

    private async Task GuardAsync(Func<Task> action, Action<Exception>? onFailure = null)
    {
        try { await action(); }
        // Cancellation is expected when a page unloads mid-load, so it is not an error to report.
        catch (OperationCanceledException) { }
        catch (Exception ex) { Fail(ex, onFailure); }
    }

    private void Fail(Exception ex, Action<Exception>? onFailure)
    {
        if (onFailure != null) onFailure(ex);
        else Report(ex);
    }


    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        animatedArtworkCts?.Cancel();
        animatedArtworkCts?.Dispose();
        CancelCollectionResolution();
        ExtensionRegistry.EventRaised -= OnExtensionEventRaised;
        foreach (var engine in Engines)
        {
            engine.Failed -= OnPlaybackFailed;
            if (engine is IPlaybackCompletionSource completion) completion.Completed -= OnPlaybackCompleted;
            if (engine is IContinuousPlayback continuous) continuous.NowPlayingChanged -= OnNowPlayingChanged;
        }
        libraryCatalog?.Dispose();
        if (libraryIndexer is not null)
        {
            libraryIndexer.IndexingFailed -= OnLibraryIndexingFailed;
            libraryIndexer.Dispose();
        }
        foreach (var engine in Engines) engine.Dispose();
    }
}
