using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;
using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.System;
using Rise.App.Player.Extensions;
using Rise.App.Player.Hub;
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
    private int seekBackSeconds = PlayerSettingsStore.DefaultSeekBackSeconds;
    private int seekForwardSeconds = PlayerSettingsStore.DefaultSeekForwardSeconds;

    public int SeekBackSeconds
    {
        get => seekBackSeconds;
        set
        {
            var normalized = PlayerSettingsStore.Fit(SettingKey.PlayerSeekBackSeconds, value);
            if (!SetProperty(ref seekBackSeconds, normalized)) return;
            if (!restoringSettings) PlayerSettingsStore.Instance.SeekBackSeconds = normalized;
        }
    }

    public int SeekForwardSeconds
    {
        get => seekForwardSeconds;
        set
        {
            var normalized = PlayerSettingsStore.Fit(SettingKey.PlayerSeekForwardSeconds, value);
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
    /// <summary>A row for every song in the queue, in the order they play.</summary>
    internal List<QueueItem> QueueItems { get; } = new();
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

    /// <summary>Raised with the name of someone to show in the hub.</summary>
    public event EventHandler<string>? PersonRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? LyricsSettingsRequested;
    public event EventHandler? ControlsVisibilityChanged;
    public void NotifyControlsVisibilityChanged() => ControlsVisibilityChanged?.Invoke(this, EventArgs.Empty);

    // Raised once per opened video with its native (rotation-corrected) pixel size, for auto resize.
    public event EventHandler<VideoSize>? VideoSizeReady;
    public event EventHandler? FullScreenRequested;
    public event EventHandler? CompactOverlayRequested;
    public event EventHandler? AdvancedConsoleRequested;
    public event EventHandler? VisualisationChanging;
    public event EventHandler? VisualisationChanged;
    public event EventHandler? PlaybackEnded;

    public void ApplyCrossfadeSettings()
    {
        var seconds = PlayerSettingsStore.Instance.CrossfadeEnabled ? PlayerSettingsStore.Instance.CrossfadeSeconds : 0;
        foreach (var engine in Engines)
            if (engine is ICrossfadePlayback crossfade) crossfade.CrossfadeSeconds = seconds;
    }

    public void ApplySmartVolume()
    {
        var enabled = PlayerSettingsStore.Instance.SmartVolume;
        foreach (var engine in Engines)
            if (engine is ISmartVolumePlayback levelled) levelled.SmartVolume = enabled;
    }

    // Starts libmpv in the background, so the first open does not wait for it. With a streaming service signed in it waits
    // for the first local file, and the service's player, which takes far more memory, for a song that is about to play.
    public void WarmPlayback()
    {
        if (StreamingSessionStore.First is null) (mediaPlayback as IPlaybackWarmUp)?.WarmUp();
        foreach (var engine in streamingPlayback) (engine as ServicePlaybackService)?.Ready();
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
            MemoryTrimmer.TrimSoon();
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
            dispatcher.Enqueue(() => VisualiserMode = false);
        }
        else if (eventName == PlayerEvents.CloseSidebar)
        {
            dispatcher.Enqueue(() => { if (ShowLyrics) ToggleSidebarCommand.Execute(null); });
        }
        else if (eventName == PlayerEvents.ToggleSidebarPin)
        {
            dispatcher.Enqueue(ToggleSidebarPin);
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
        FitMode = UsualFit;
        PlayerSettingsStore.Instance.Changed += OnSettingChanged;
        StreamingShell.Client.SongSentHere += OnSongSentHere;
        StreamingShell.Client.SpotifyDevicesChanged += OnSpotifyDevicesChanged;
        StreamingShell.Client.SpotifyQueueChanged += OnSpotifyQueueChanged;
        StreamingShell.Client.PlayerChanged += OnPlayerChanged;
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
            WriteWithPlaybackPausedAsync(PathsOf(payload) ?? [PathOf(payload)], () => ExtensionRegistry.InvokeFirst(ExtensionRegistry.SaveRequest, payload));
        ExtensionHost.Services[PlayerEvents.OpenMediaService] = _ => InvokeOnUiAsync(() => OpenFilesCommand.Execute(null));
        ExtensionHost.Services[PlayerEvents.AddMediaFoldersService] = _ => InvokeOnUiAsync(() => OpenFolderCommand.Execute(null));
        ExtensionHost.Services[PlayerEvents.OpenSettingsService] = payload => InvokeOnUiAsync(() =>
        {
            if (payload is { ValueKind: System.Text.Json.JsonValueKind.Object } request && request.TryGetProperty("page", out var page) && page.GetString() == "lyrics")
                LyricsSettingsRequested?.Invoke(this, EventArgs.Empty);
            else OpenSettings();
        });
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
        // Someone a song credits, such as its writer: the shell opens their page, or searches for them.
        ExtensionHost.Services["host.showPerson"] = payload => InvokeOnUiAsync(() =>
        {
            if (payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } person)
                PersonRequested?.Invoke(this, person);
        });
        ExtensionHost.Services["host.showNotice"] = payload => InvokeOnUiAsync(() =>
        {
            if (payload is { ValueKind: System.Text.Json.JsonValueKind.Object } obj &&
                obj.TryGetProperty("message", out var msg) && msg.GetString() is { Length: > 0 } message)
            {
                var glyph = obj.TryGetProperty("glyph", out var g) ? g.GetString() : null;
                ShowStatusNotice(message, glyph);
            }
        });
        var (savedVis, savedVisMode) = PlayerSettingsStore.Instance.Visualisation;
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
        ApplySmartVolume();
        _ = Task.Run(async () =>
        {
            await Task.Delay(500).ConfigureAwait(false);
            await RefreshEqualiserStatusAsync().ConfigureAwait(false);
            await RefreshDiscAvailabilityAsync().ConfigureAwait(false);
        });
    }

    private bool restoringSettings;

    /// <summary>Goes by what is stored again, after settings were put back to their defaults.</summary>
    internal async Task TakeUpSettingsAsync(SettingsArea area)
    {
        var store = PlayerSettingsStore.Instance;
        bool Has(string key) => area.Keys.Contains(key);

        if (Has(SettingKey.PlayerSeekBackSeconds))
        {
            restoringSettings = true;
            try { (SeekBackSeconds, SeekForwardSeconds) = (store.SeekBackSeconds, store.SeekForwardSeconds); }
            finally { restoringSettings = false; }
        }
        if (Has(SettingKey.PlayerTransportPreset)) TakeUpTransportSettings();
        if (Has(SettingKey.PlayerCrossfadeEnabled)) ApplyCrossfadeSettings();
        if (Has(SettingKey.PlayerSmartVolume)) ApplySmartVolume();
        if (Has(SettingKey.PlayerVolumeBoostPercent)) ApplyVolumeBoost();
        if (Has(SettingKey.PlayerAudioDevice)) SetAudioDevice(store.AudioDevice);
        if (Has(SettingKey.SubtitleFontSize))
        {
            CurrentSubtitleStyle = store.SubtitleStyle;
            ApplySubtitleStyle();
        }
        if (Has(SettingKey.PlayerControlsShowWhenPaused)) NotifyControlsVisibilityChanged();
        if (Has(SettingKey.PrivacyShowRecentMedia)) RefreshRecentlyPlayed();
        if (area.HasSound)
        {
            if (!IsPitchPreserved) TogglePreservePitch();
            if (SoundProfile != SoundProfile.Flat) SelectSoundProfile(nameof(SoundProfile.Flat));
        }
        if (Has(SettingKey.PlayerVisualisation))
        {
            // Changing one of them stores both.
            var (visualisation, isVisualiser) = store.Visualisation;
            RefreshVisualiserPalette();
            await SelectVisualisationAsync(visualisation);
            VisualiserMode = isVisualiser;
        }
    }

    // Runs a UI command requested by an extension on the UI thread and returns straight away.
    private Task<System.Text.Json.JsonElement?> InvokeOnUiAsync(Action action)
    {
        dispatcher.Enqueue(action);
        return Task.FromResult<System.Text.Json.JsonElement?>(null);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(VisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaVisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    [NotifyPropertyChangedFor(nameof(VideoControlsVisibility))]
    [NotifyPropertyChangedFor(nameof(MusicControlsVisibility))]
    [NotifyPropertyChangedFor(nameof(NoMediaVisibility))]
    [NotifyPropertyChangedFor(nameof(CanVisualise))]
    [NotifyPropertyChangedFor(nameof(CanControl))]
    [NotifyPropertyChangedFor(nameof(CanSetVideoFit))]
    [NotifyPropertyChangedFor(nameof(CanFullScreen))]
    [NotifyPropertyChangedFor(nameof(CanOpenFileLocation))]
    [NotifyPropertyChangedFor(nameof(CanShareCurrent))]
    [NotifyPropertyChangedFor(nameof(IsMusic))]
    [NotifyPropertyChangedFor(nameof(CanShowSidebar))]
    [NotifyPropertyChangedFor(nameof(CanShowTracks))]
    [NotifyPropertyChangedFor(nameof(HasPrevious))]
    [NotifyPropertyChangedFor(nameof(HasNext))]
    [NotifyPropertyChangedFor(nameof(CanShuffle))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvanced))]
    [NotifyPropertyChangedFor(nameof(CanChangeSpeed))]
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
    [NotifyPropertyChangedFor(nameof(CanShowSidebar))]
    [NotifyPropertyChangedFor(nameof(CanShowTracks))]
    [NotifyPropertyChangedFor(nameof(HasPrevious))]
    [NotifyPropertyChangedFor(nameof(HasNext))]
    [NotifyPropertyChangedFor(nameof(CanShuffle))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvanced))]
    [NotifyPropertyChangedFor(nameof(CanChangeSpeed))]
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
            var (hasAudioCd, video) = await Task.Run(() =>
                (DiscHelper.FindReadyDrive(dvd: false) != null, DiscHelper.FindReadyDrive(dvd: true)));
            dispatcher.Enqueue(() =>
            {
                if (disposed) return;
                HasAudioCd = hasAudioCd;
                HasDvd = video is not null;
                insertedVideoDisc = video?.Disc is { } kind ? DiscHelper.BuildDiscUri(kind, video.Name) : null;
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

    private void OfferOrResume(string path)
    {
        var start = ResumeStore.StartFor(path);
        pendingAutoResumeMs = start.Kind == ResumeStartKind.Seek ? start.PositionMs : 0;
        ResumeOfferMs = start.Kind == ResumeStartKind.Offer ? start.PositionMs : 0;
    }

    // Auto-resume waits until the file reports itself as seekable, which only happens after the first refresh.
    private long pendingAutoResumeMs;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(VisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaVisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    [NotifyPropertyChangedFor(nameof(VideoControlsVisibility))]
    [NotifyPropertyChangedFor(nameof(MusicControlsVisibility))]
    [NotifyPropertyChangedFor(nameof(NoMediaVisibility))]
    [NotifyPropertyChangedFor(nameof(CanVisualise))]
    [NotifyPropertyChangedFor(nameof(CanSetVideoFit))]
    [NotifyPropertyChangedFor(nameof(CanFullScreen))]
    [NotifyPropertyChangedFor(nameof(CanOpenFileLocation))]
    [NotifyPropertyChangedFor(nameof(CanShareCurrent))]
    [NotifyPropertyChangedFor(nameof(IsMusic))]
    [NotifyPropertyChangedFor(nameof(CanShowSidebar))]
    [NotifyPropertyChangedFor(nameof(CanShowTracks))]
    [NotifyPropertyChangedFor(nameof(TrackArtistAlbum))]
    [NotifyPropertyChangedFor(nameof(FullTrackInfoSummary))]
    [NotifyPropertyChangedFor(nameof(CanUseAdvanced))]
    [NotifyPropertyChangedFor(nameof(CanChangeSpeed))]
    [NotifyPropertyChangedFor(nameof(CanMute))]
    [NotifyPropertyChangedFor(nameof(CanRepeat))]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    [NotifyPropertyChangedFor(nameof(CanSelectSubtitleTracks))]
    public partial MediaProperties? Properties { get; set; }

    /// <summary>The current album's animated cover, shown over the still art while it plays; null when it has none.</summary>
    [ObservableProperty] public partial Uri? AnimatedArtwork { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseGlyph))]
    public partial string PlayPauseText { get; set; } = Strings.Get("Vm_Play.Text");
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayPauseGlyph))]
    public partial bool IsPlaying { get; set; }

    // Pausing for less than this changes nothing, as there can be a gap between two songs.
    private static readonly TimeSpan Pauses = TimeSpan.FromMilliseconds(150);

    /// <summary>Whether there is music for the visualiser to follow. While it is paused, the album art is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(VisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaVisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    public partial bool IsMusicMoving { get; private set; }

    private void FollowPlaying(bool isPlaying)
    {
        if (isPlaying) IsMusicMoving = true;
        else _ = RestVisualiserAsync();
    }

    private async Task RestVisualiserAsync()
    {
        do await Task.Delay(Pauses);
        // Another song is on its way.
        while (IsBusy && !IsPlaying && !disposed);
        if (!IsPlaying && !disposed) IsMusicMoving = false;
    }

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
            introShownFrom = positionMs;
            OnPropertyChanged(nameof(SkipIntroVisibility));
        }
        // Someone who went back in it is offered it again.
        introShownFrom = Math.Min(introShownFrom, positionMs);
        IsSkipIntroOffered = intro is not null && PlaybackTiming.OffersSkip(introShownFrom, positionMs, PlaybackSpeed);
    }

    private double introShownFrom;

    /// <summary>Whether the button to skip an intro shows. It goes away after some seconds.</summary>
    [ObservableProperty] public partial bool IsSkipIntroOffered { get; private set; }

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
    private int volume = PlayerSettingsStore.Instance.Volume;
    // Upper slider bound: 100 plus the user's volume boost setting.
    public int MaxVolume => OtherDevice is null ? 100 + PlayerSettingsStore.Instance.VolumeBoostPercent : 100;
    public void ApplyVolumeBoost()
    {
        if (mediaPlayback is MpvPlaybackService mpv) mpv.VolumeBoostPercent = PlayerSettingsStore.Instance.VolumeBoostPercent;
        OnPropertyChanged(nameof(MaxVolume));
    }
    public int Volume
    {
        get => OtherDevice is null ? volume : otherDevice?.Volume ?? 0;
        set
        {
            if (OtherDevice is not null)
            {
                SetOtherVolume(value);
                return;
            }
            if (!SetProperty(ref volume, value)) return;
            PlayerSettingsStore.Instance.Volume = Math.Min(value, 100);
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
    /// <summary>The window is a small one that stays on top of the others.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(VisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaVisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    public partial bool IsCompactOverlay { get; set; }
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

    public string MuteGlyph => IsSilent ? "\uE74F" : !CanChangeVolume ? "\uE995" : Volume switch
    {
        <= 0 => "\uE992",
        <= 33 => "\uE993",
        <= 66 => "\uE994",
        _ => "\uE995"
    };
    public string MuteText => IsSilent ? Strings.Get("Vm_Unmute.Text") : Strings.Get("Vm_Mute.Text");
    public bool CanUseAdvanced => CanControl && playback is IAdvancedPlaybackService && Properties != null;
    // A radio station may be live.
    public bool CanChangeSpeed => CanUseAdvanced ||
        (CanControl && Properties != null && playback is ISpeedPlayback && playback is not IContinuousPlayback { CanSkip: true });
    public bool CanMute => CanSetVolume;

    /// <summary>
    /// True while the item plays through an engine that never hands the app its audio (Apple Music plays inside Apple's
    /// protected web player), so sound profiles and playback effects cannot apply to it.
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
    public bool CanSetVideoFit => CanControl && Properties?.IsVideo == true;
    public bool CanFullScreen => CanControl;
    public bool CanShowTracks => CanUseAdvanced && Properties?.IsVideo == true;
    public bool IsMusic => HasMedia && Properties?.IsVideo != true;
    public string TrackArtistAlbum => Properties == null ? "" : string.Join(" • ", new[] { Properties.Artist, Properties.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));

    // Pushes the background and palette options to the visualiser renderer, if one is loaded.
    private void ApplyVisualiserState()
    {
        if (!VisualiserExtensionLoaded) return;
        FrameRendererFacade.SetTransparentBackground(false);
        FrameRendererFacade.SetUseAlbumArtColours(PlayerSettingsStore.Instance.UseAlbumArtVisualiserColors);
        VisualiserPalette.Apply(Properties?.AlbumArt);
        FrameRendererFacade.SelectPreset();
    }

    public void RefreshVisualiserPalette()
    {
        if (!VisualiserExtensionLoaded) return;
        FrameRendererFacade.SetUseAlbumArtColours(PlayerSettingsStore.Instance.UseAlbumArtVisualiserColors);
        VisualiserPalette.Apply(Properties?.AlbumArt);
    }

    [ObservableProperty] public partial bool ShowLyrics { get; set; }

    // Reported by the lyrics extension. The player only needs to know whether any lyric lines exist, to gate its controls.
    public bool HasLyrics { get; private set; }

    [RelayCommand]
    private void ToggleFullScreen()
    {
        if (CanFullScreen) FullScreenRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ToggleCompactOverlay()
    {
        if (HasMedia) CompactOverlayRequested?.Invoke(this, EventArgs.Empty);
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
    private void ToggleMute()
    {
        if (OtherDevice is null) SetMuted(!IsMuted);
        else SetOtherVolume(IsSilent ? volumeBeforeMute : 0);
    }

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
        if (!CanChangeSpeed) return;
        if (!double.TryParse(option, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) || speed <= 0) return;
        if (playback is ISpeedPlayback service)
        {
            service.SetSpeed(speed, IsPitchPreserved);
            hasOtherSpeed = true;
            KeepSpeed(speed);
        }
        else
        {
            UseAdvanced(advanced =>
            {
                WriteSpeed(advanced, speed);
                KeepSpeed(speed);
            });
        }
    }

    // Set while mpv does not know the speed that was chosen for a streamed song.
    private bool hasOtherSpeed;

    private static void WriteSpeed(IAdvancedPlaybackService service, double speed) =>
        service.WriteProperty("speed", speed.ToString("0.##", CultureInfo.InvariantCulture));

    private void KeepSpeed(double speed)
    {
        PlaybackSpeed = speed;
        // Used the next time the app starts, if it is to be kept.
        PlayerSettingsStore.Instance.Put(SettingKey.PlayerSpeedPercent, (int)Math.Round(speed * 100));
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
        if (playback is ISpeedPlayback streamed) streamed.SetSpeed(PlaybackSpeed, next);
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
        var state = EqualiserBridge.Choose(profile);
        lastEqualiserRevision = state.Revision;
        SoundProfile = profile;
        if (CanUseAdvanced)
        {
            UseAdvanced(service => service.WriteProperty("af", state.Filter));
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
            // The next refresh finds out whether the app can draw what was chosen.
            lastSlowRefresh = 0;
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
            Error = Strings.Get("Vm_Open_Media_First.Text");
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
        if (playback is not IAdvancedPlaybackService service) return;
        Guard(() => service.WriteProperty("audio-device", device.Length == 0 ? "auto" : device), ex => Error = ex.Message);
    }

    public void ApplySubtitleStyle()
    {
        if (!CanUseAdvanced) return;
        var style = PlayerSettingsStore.Instance.SubtitleStyle;
        CurrentSubtitleStyle = style;
        UseAdvanced(service =>
        {
            foreach (var property in style.ToMpvProperties())
                service.WriteProperty(property[0], property[1]);
            service.WriteProperty("sub-visibility", MpvValues.ToFlag(mpvDrawsSubtitles));
        });
    }

    private SubtitleStyle? currentSubtitleStyle;

    internal SubtitleStyle CurrentSubtitleStyle
    {
        get => currentSubtitleStyle ??= PlayerSettingsStore.Instance.SubtitleStyle;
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
    public Visibility ArtworkVisibility => (HasMedia && Properties?.IsVideo != true && !UsesVisualisation).ToVisibility();
    public string PlayPauseGlyph => IsPlaying ? "\uE62E" : "\uF5B0";
    public bool CanControl => HasMedia && !IsBusy;
    public bool HasMultipleFiles => HasMedia && queue.HasMultiple;

    public bool CanShuffle => CanControl && queue.HasMultiple;
    public bool HasPrevious => CanControl && (queue.CanStepPrevious(RepeatsAll, IsShuffling) || (CanSeek && RestartsFirst));
    // A radio station is endless: Next moves it on to its next song rather than leaving it.
    public bool HasNext => CanControl && (IsContinuousItemPlaying || queue.CanStepNext(RepeatsAll, IsShuffling));

    private bool IsContinuousItemPlaying => playback is IContinuousPlayback { CanSkip: true };
    // They follow what this computer plays, so a song on another device has nothing for them.
    private bool SupportsVisualisation => Properties is { IsVideo: false } && OtherDevice is null;
    // There is either the visualiser or the album art. Without the visualiser's extension, and in the small window, it is the
    // album art.
    private bool UsesVisualisation => VisualiserMode && IsMusicMoving && !IsCompactOverlay && SupportsVisualisation && VisualiserExtensionLoaded && CanShow(Visualisation);

    // A song without a Canvas has its album art shown instead.
    private bool CanShow(AudioVisualisation visualisation) =>
        visualisation != AudioVisualisation.AlbumArt && (visualisation != AudioVisualisation.SpotifyCanvas || SongCanvas is not null);

    public bool IsVisualising => HasMedia && UsesVisualisation;
    public Visibility VisualiserVisibility => (IsVisualising && !ShowsMedia).ToVisibility();
    public Visibility MediaVisualiserVisibility => (IsVisualising && ShowsMedia).ToVisibility();
    /// <summary>Whether the visualiser is one of pictures or videos of the music, rather than one that is drawn.</summary>
    internal bool ShowsMedia => Visualisation is AudioVisualisation.ArtistImages or AudioVisualisation.SpotifyCanvas;
    public bool IsImmersive => HasMedia && (Properties?.IsVideo == true || UsesVisualisation);
    public bool CanOpenFileLocation => HasMedia && queue.Count > 0
        && MediaSource.Allows(queue.Current, MediaActions.ShowInExplorer) && File.Exists(queue.Current);

    /// <summary>Whether Windows can give what is open to a device nearby.</summary>
    public bool CanCast => HasMedia && CastingDevices.CanCast(Properties?.Path);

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
    public Visibility MusicControlsVisibility => IsMusic.ToVisibility();
    public bool VisualiserExtensionLoaded => FrameRendererFacade.IsAvailable;

    public bool CanVisualise => CanControl && SupportsVisualisation && VisualiserExtensionLoaded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(VisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaVisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    public partial bool VisualiserMode { get; set; }

    partial void OnVisualiserModeChanged(bool value)
    {
        if (!restoringSettings) PlayerSettingsStore.Instance.Visualisation = (Visualisation, value);
        FollowCanvas();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(VisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaVisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    public partial AudioVisualisation Visualisation { get; set; }

    partial void OnVisualisationChanged(AudioVisualisation value)
    {
        if (!restoringSettings) PlayerSettingsStore.Instance.Visualisation = (value, VisualiserMode);
        FollowCanvas();
    }

    // Choosing a visualiser also turns it on.
    [RelayCommand]
    private async Task ChangeVisualisationAsync(string option)
    {
        if (!Enum.TryParse<AudioVisualisation>(option, out var selected) || !Enum.IsDefined(selected))
        {
            Error = Strings.Format("Vm_Unknown_Audio_Display.Text", option);
            return;
        }
        await SelectVisualisationAsync(selected);
        VisualiserMode = true;
    }

    public async Task SelectVisualisationAsync(AudioVisualisation selected)
    {
        if (selected == Visualisation) return;
        if (!Enum.IsDefined(selected)) throw new ArgumentOutOfRangeException(nameof(selected));
        // Known beforehand, one visualiser can go straight over into the other.
        if (selected == AudioVisualisation.SpotifyCanvas && IsVisualising) await Task.WhenAny(FindCanvasAsync(), Task.Delay(LongestCanvasWait));
        // Where the visualiser comes or goes with this, the page animates that by itself.
        if (!IsVisualising || !CanShow(selected))
        {
            Visualisation = selected;
            return;
        }
        VisualisationChanging?.Invoke(this, EventArgs.Empty);
        await Task.Delay(160);
        Visualisation = selected;
        VisualisationChanged?.Invoke(this, EventArgs.Empty);
    }

    private static readonly TimeSpan LongestCanvasWait = TimeSpan.FromSeconds(2.5);

    private (string Path, string Title, string Artist)? canvasFor;
    private Task canvasLookup = Task.CompletedTask;

    /// <summary>The looping video Spotify has for the song; null when there is none, or none is known yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VideoVisibility))]
    [NotifyPropertyChangedFor(nameof(ArtworkVisibility))]
    [NotifyPropertyChangedFor(nameof(CanSelectAudioTracks))]
    [NotifyPropertyChangedFor(nameof(IsVisualising))]
    [NotifyPropertyChangedFor(nameof(VisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(MediaVisualiserVisibility))]
    [NotifyPropertyChangedFor(nameof(IsImmersive))]
    public partial Uri? SongCanvas { get; private set; }

    private bool WantsCanvas => VisualiserMode && Visualisation == AudioVisualisation.SpotifyCanvas;

    private void FollowCanvas()
    {
        if (WantsCanvas) _ = FindCanvasAsync();
    }

    // The last song's video plays on until it is known whether this one has its own, so that the album art does not come
    // up between the two.
    private Task FindCanvasAsync()
    {
        if (Properties is not { IsVideo: false } song || string.IsNullOrWhiteSpace(song.Title)) return Task.CompletedTask;
        var wanted = (song.Path, song.Title, song.Artist);
        if (wanted == canvasFor) return canvasLookup;
        canvasFor = wanted;
        // It is from some song before.
        if (!WantsCanvas) SongCanvas = null;
        return canvasLookup = LookUpCanvasAsync(wanted);
    }

    private async Task LookUpCanvasAsync((string Path, string Title, string Artist) song)
    {
        Uri? found = null;
        try
        {
            if (PerformancePlan.Current.PlaysMotionArt &&
                await StreamingShell.Client.SongCanvasAsync(song.Title, song.Artist, song.Path) is { } url) found = new Uri(url);
        }
        catch (Exception ex)
        {
            AppLog.Append("visualiser.log", $"The Canvas of '{song.Title}' could not be looked up: {ex.Message}");
        }
        if (canvasFor == song && !disposed) SongCanvas = found;
    }

    // The listener's presets, which are drawn as AudioVisualisation.Custom.
    public VisualiserPreset[] VisualiserPresets { get; private set; } = [];

    private string? chosenPreset;

    /// <summary>The preset that is the visualiser now, if one is.</summary>
    public string? CurrentVisualiserPreset => Visualisation == AudioVisualisation.Custom ? chosenPreset : null;

    /// <summary>Looks at the presets again, since the listener can put files in their folder at any time.</summary>
    internal void RefreshVisualiserPresets()
    {
        var (all, chosen) = FrameRendererFacade.Presets();
        if (chosen == chosenPreset && all.SequenceEqual(VisualiserPresets)) return;
        (VisualiserPresets, chosenPreset) = (all, chosen);
        OnPropertyChanged(nameof(VisualiserPresets));
        OnPropertyChanged(nameof(CurrentVisualiserPreset));
    }

    [RelayCommand]
    private Task ChooseVisualiserPresetAsync(string id) => GuardAsync(async () =>
    {
        if (id == CurrentVisualiserPreset)
        {
            VisualiserMode = true;
            return;
        }
        var isFading = VisualiserMode && Visualisation == AudioVisualisation.Custom && CanVisualise;
        if (isFading)
        {
            VisualisationChanging?.Invoke(this, EventArgs.Empty);
            await Task.Delay(160);
        }
        FrameRendererFacade.SelectPreset(id);
        RefreshVisualiserPresets();
        if (isFading) VisualisationChanged?.Invoke(this, EventArgs.Empty);
        else await SelectVisualisationAsync(AudioVisualisation.Custom);
        VisualiserMode = true;
    });

    // Asks for a preset, and shows it. Nothing changes when the listener chooses none.
    [RelayCommand]
    private Task AddVisualiserAsync() => GuardAsync(async () =>
    {
        if (await ExtensionRegistry.InvokeFirst(VisualiserRequests.AddPreset) is { ValueKind: JsonValueKind.Object })
            await ShowCustomVisualiserAsync();
    });

    private async Task ShowCustomVisualiserAsync()
    {
        RefreshVisualiserPresets();
        await SelectVisualisationAsync(AudioVisualisation.Custom);
        VisualiserMode = true;
    }

    // An extension that has chosen a preset by itself raises this.
    private void OnShowVisualisationRequested() => Run(ShowCustomVisualiserAsync);

    public event EventHandler<bool>? WaitForDiscRequested;
    /// <summary>A disc is about to be read, which takes a few seconds.</summary>
    public event EventHandler? AudioCdOpening;
    public event EventHandler<AudioCdDisc>? AudioCdOpened;
    /// <summary>There is no disc to show, for the reason given.</summary>
    public event EventHandler<string>? AudioCdUnavailable;
    private bool openingAudioCd;

    internal Task PlayDiscDriveAsync(bool dvd, string driveName) =>
        OpenAsync(new[] { DiscHelper.BuildDiscUri(dvd ? DiscKind.Dvd : DiscKind.AudioCd, driveName) });

    internal Task PlayDiscDriveAsync(DiscKind kind, string driveName) =>
        OpenAsync(new[] { DiscHelper.BuildDiscUri(kind, driveName) });

    internal Task ShowAudioCdAsync(string driveName)
    {
        AudioCdOpening?.Invoke(this, EventArgs.Empty);
        return ReadAudioCdAsync(driveName);
    }

    // Reads the audio CD and raises AudioCdOpened so the hub shows its album page.
    private Task ReadAudioCdAsync(string driveName) => GuardAsync(async () =>
    {
        var disc = await AudioCdService.LoadAsync(driveName);
        if (disposed) return;
        AudioCdRegistry.Register(disc);
        AudioCdOpened?.Invoke(this, disc);
    }, ex => AudioCdUnavailable?.Invoke(this, Strings.Format("Cd_ReadFailed.Text", ex.Message)));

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
        AudioCdOpening?.Invoke(this, EventArgs.Empty);
        try
        {
            var drive = await Task.Run(() => DiscHelper.FindReadyDrive(false));
            if (drive is not null)
            {
                await ReadAudioCdAsync(drive.Name);
                return;
            }

            var hasDrive = await Task.Run(() => OpticalDrive.All().Count > 0);
            AudioCdUnavailable?.Invoke(this, Strings.Get(hasDrive ? "Cd_Insert_Title.Text" : "Vm_No_Optical_Drive.Text"));
            if (hasDrive) WaitForDiscRequested?.Invoke(this, false);
        }
        finally { openingAudioCd = false; }
    }

    private async Task OpenVideoDiscAsync()
    {
        if (disposed || IsBusy || IsOpeningVideoDisc) return;
        Error = "";
        // Asking a drive whether it is ready can wait for the disc to spin up.
        var (driveName, kind, hasDrive) = await Task.Run(() =>
        {
            var ready = DiscHelper.FindReadyDrive(true);
            if (ready is null) return ((string?)null, DiscKind.Dvd, OpticalDrive.All().Count > 0);
            return (ready.Name, ready.Disc ?? DiscKind.Dvd, true);
        });
        if (disposed) return;
        if (driveName is not null)
        {
            IsOpeningVideoDisc = true;
            try { await GuardAsync(() => PlayDiscDriveAsync(kind, driveName)); }
            finally { IsOpeningVideoDisc = false; }
            return;
        }

        if (hasDrive)
            WaitForDiscRequested?.Invoke(this, true);
        else
            Error = Strings.Get("Vm_No_Optical_Drive.Text");
    }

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
        new(PlayerSettingsStore.Instance.LibraryFolders.Select(path => new LibraryFolderItem(path)));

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
        PlayerSettingsStore.Instance.LibraryFolders = LibraryFolders.Select(folder => folder.Path).ToList();

    public Task<string?> PickFolderPathAsync() => folderPicker.PickFolderPathAsync();

    public Task RipAudioCdAsync(AudioCdDisc disc, string destinationFolder, Action<CdRipProgress> onProgress) =>
        CdRipper.RipAsync(disc, destinationFolder, PlayerSettingsStore.Instance.CdRipFormat, PlayerSettingsStore.Instance.CdRipBitrate, onProgress);

    public async Task OpenAsync(IEnumerable<string> paths, bool scanFolder = true)
    {
        if (disposed) return;
        if (IsBusy)
        {
            Error = Strings.Get("Vm_Another_File_Opening.Text");
            return;
        }
        var opening = PlaybackPlan.Open(paths.ToArray(), PlayerSettingsStore.Instance.StreamingEnabled, scanFolder);
        if (opening is Opening.Refuse refused)
        {
            Error = MediaSource.Describe(refused.Why);
            return;
        }
        CancelCollectionResolution();
        switch (opening)
        {
            case Opening.LookUp link:
                await OpenCollectionAsync(link.Link);
                break;
            case Opening.ReadDisc disc:
                if (await ReadCdTracksAsync(disc.Device) is { } tracks) await StartQueueAsync(tracks, fillsFromFolder: false);
                break;
            case Opening.Play play:
                await StartQueueAsync(play.Paths, play.FillsFromFolder);
                break;
        }
    }

    private async Task<string[]?> ReadCdTracksAsync(string device)
    {
        try
        {
            var disc = await AudioCdService.LoadAsync(device, enrichOnline: false);
            if (disposed) return null;
            AudioCdRegistry.Register(disc);
            return disc.Tracks.Select(track => track.Path).ToArray();
        }
        catch (Exception ex)
        {
            Error = Strings.Format("Cd_ReadFailed.Text", ex.Message);
            return null;
        }
    }

    private async Task StartQueueAsync(string[] paths, bool fillsFromFolder)
    {
        var scanToken = ++folderScanVersion;
        fillsFromFolder &= PlayerSettingsStore.Instance.IsOn(SettingKey.PlayerQueueFolder);
        queue.Replace(paths, 0);
        // A file is alone only until its folder joins it, so shuffle stays on for that.
        if (fillsFromFolder) RebuildQueueItems();
        else ApplyQueueReplacement();
        await OpenCurrentAsync();
        if (fillsFromFolder && !disposed) _ = ScanFolderInBackgroundAsync(paths[0], scanToken);
    }

    [RelayCommand]
    private async Task TogglePauseAsync()
    {
        if (!CanControl) return;
        await GuardAsync(async () => { await playback.TogglePauseAsync(); Refresh(); });
    }

    private async Task StopAsync()
    {
        if (!CanControl) return;
        await GuardAsync(async () => { await playback.StopAsync(); Refresh(); });
    }

    private const long RestartAfterMs = 3000;

    private static bool RestartsFirst => PlayerSettingsStore.Instance.IsOn(SettingKey.PlayerPreviousRestarts);

    [RelayCommand]
    private async Task PreviousAsync()
    {
        if (!HasPrevious) return;
        if (CanSeek && RestartsFirst && (playback.GetState().Position > RestartAfterMs || !queue.CanStepPrevious(RepeatsAll, IsShuffling)))
        {
            Seek(0);
            return;
        }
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
            await GuardAsync(continuous.SkipAsync);
            return;
        }
        LastNavigationDirection = 1;
        queue.StepNext(RepeatsAll, IsShuffling);
        await OpenCurrentAsync();
    }

    private void OpenSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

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
        AddToQueue(paths, playNext);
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

    // Lets an extension write files, of which one may be playing. Playback is stopped for the write and
    // reopened at the same position afterwards, so the file is not locked while it is saved.
    public async Task<JsonElement?> WriteWithPlaybackPausedAsync(IReadOnlyList<string> paths, Func<Task<JsonElement?>> write)
    {
        var playing = Properties is { } properties ? paths.FirstOrDefault(path => string.Equals(properties.Path, path, StringComparison.OrdinalIgnoreCase)) : null;
        if (playing is null)
        {
            var written = await RunWriteAsync(write);
            _ = ShowEditsAsync(paths);
            return written;
        }

        var state = playback.GetState();
        try
        {
            await playback.StopAsync();
            return await RunWriteAsync(write);
        }
        finally
        {
            await ReopenAfterWriteAsync(playing, state);
            _ = ShowEditsAsync(paths);
        }
    }

    public event Action<string>? MediaFileEdited;

    private async Task ShowEditsAsync(IReadOnlyList<string> paths)
    {
        foreach (var path in paths) await ShowEditAsync(path);
    }

    // Everything that keeps a file's details reads them again. The library would only notice the edit after a while, and
    // not at all in a folder that cannot be watched, such as some network drives.
    private async Task ShowEditAsync(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        MediaTagReader.Forget(path);
        AlbumCardArtwork.ClearMemory();
        try
        {
            await LibraryIndexer.RefreshFileAsync(path);
        }
        catch (Exception ex) when (ex is Rise.Library.Native.RiseCoreException or ObjectDisposedException)
        {
            AppLog.Append("library.log", $"Could not read an edited file again: {ex.Message}");
        }
        var tags = await Task.Run(() => MediaTagReader.Read(path));
        dispatcher.Enqueue(() =>
        {
            if (disposed) return;
            var queued = QueueItems.Where(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)).ToArray();
            foreach (var item in queued) item.UpdateMetadata(tags.Title, tags.Artist, tags.Album, tags.Artwork);
            if (queued.Length > 0) RefreshQueueAfterTags();
            if (RecentlyPlayed.FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)) is { } recent)
            {
                RecentlyPlayedStore.Update(recent with { Title = tags.Title, Artist = tags.Artist, Album = tags.Album });
                RefreshRecentlyPlayed();
            }
            MediaFileEdited?.Invoke(path);
        });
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
            if (playback is MpvPlaybackService mpv)
                reloaded = await mpv.OpenAsync(path, state.Position, !state.IsPlaying);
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

    // Tells every extension whether the sidebar is open. Each extension decides what to render.
    public void RaiseSidebarVisibility(bool open)
    {
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(new OpenStatePayload(open), AppJsonContext.Default.OpenStatePayload);
        ExtensionRegistry.Broadcast(PlayerEvents.SidebarVisibility, payload);
        // An extension may have loaded since the last change.
        if (open) BroadcastSidebarPinned();
        MemoryTrimmer.TrimSoon();
    }

    private bool isSidebarPinned = PlayerSettingsStore.Instance.SidebarPinned;

    /// <summary>Whether the sidebar takes a column beside the content, here and in the hub, instead of lying over it.</summary>
    public bool IsSidebarPinned
    {
        get => isSidebarPinned;
        set
        {
            if (!SetProperty(ref isSidebarPinned, value)) return;
            PlayerSettingsStore.Instance.SidebarPinned = value;
            BroadcastSidebarPinned();
        }
    }

    [RelayCommand]
    private void ToggleSidebarPin() => IsSidebarPinned = !IsSidebarPinned;

    private void BroadcastSidebarPinned()
    {
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(new PinnedStatePayload(IsSidebarPinned), AppJsonContext.Default.PinnedStatePayload);
        ExtensionRegistry.Broadcast(PlayerEvents.SidebarPinned, payload);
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
        // A shuffle carries on from that song rather than mixing again, so what was up next still is.
        queue.JumpTo(item.Index, IsShuffling);
        await OpenCurrentAsync();
    }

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
            AddFilesToQueue(selected);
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
    // Installs a local .rmpx file after the caller has confirmed it.
    public Task InstallLocalExtensionAsync(string path) =>
        GuardAsync(async () => OnExtensionInstalled(await Task.Run(() => ExtensionStore.Packages.Install(path))));

    internal async Task<bool> InstallFromCatalogAsync(CatalogEntry entry)
    {
        var installed = false;
        await GuardAsync(async () =>
        {
            var manifest = await ExtensionStore.Packages.InstallAsync(StreamingShell.Client, entry);
            OnExtensionInstalled(manifest);
            installed = true;
        });
        return installed;
    }

    private void OnExtensionInstalled(ExtensionListing manifest)
    {
        RaiseExtensionState();
        ReloadExtensionsAfterChangeInBackground();
        ExtensionLifecycle.RefreshShellMenuInBackground();
        ShowExtensionNotice(Strings.Format("Vm_Installed_Extension.Text", manifest.Name, manifest.Version), manifest.Glyph, ExtensionStore.Packages.KeepIcon(manifest.Id));
    }

    public bool RemoveExtension(string id, string displayName)
    {
        var removed = false;
        Guard(() =>
        {
            var installedManifest = ExtensionStore.Packages.Installed().FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
            var glyph = installedManifest?.Glyph;
            var iconPath = installedManifest is null ? null : ExtensionStore.Packages.KeepIcon(installedManifest.Id);
            var result = ExtensionStore.Packages.Uninstall(id);
            if (result == ExtensionRemoval.NotFound) return;
            ExtensionLifecycle.ReleaseProvider(id);
            RaiseExtensionState();
            ExtensionLifecycle.RefreshShellMenuInBackground();
            ExtensionsReloaded?.Invoke();
            ShowExtensionNotice(result == ExtensionRemoval.PendingRestart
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
        ExtensionNoticeGlyph = ExtensionPackages.Glyph(glyphHex) ?? "\uE42F";
        ExtensionNoticeIconPath = iconPath ?? "";
        IsExtensionNotice = true;
    }

    // Extension providers are swapped at runtime, so every value derived from them must notify its bindings.
    private void RaiseExtensionState()
    {
        OnPropertyChanged(nameof(CanShowSidebar));
        OnPropertyChanged(nameof(CanOpenProperties));
        OnPropertyChanged(nameof(VisualiserExtensionLoaded));
        RefreshVisualiserPresets();
        NotifyVisualiser();
    }

    private void NotifyVisualiser()
    {
        OnPropertyChanged(nameof(CanVisualise));
        OnPropertyChanged(nameof(VisualiserVisibility));
        OnPropertyChanged(nameof(MediaVisualiserVisibility));
        OnPropertyChanged(nameof(IsVisualising));
        OnPropertyChanged(nameof(IsImmersive));
        OnPropertyChanged(nameof(VideoVisibility));
        OnPropertyChanged(nameof(ArtworkVisibility));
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

        switch (queue.DropUnder(rootPath))
        {
            case QueueRemoval.Everything:
                await CloseMediaAsync();
                break;
            case QueueRemoval.Removed:
                folderScanVersion++;
                ApplyQueueReplacement();
                NotifyNavigation();
                UpdateNextPath();
                break;
        }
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
        if (disposed || queue.Count == 0 || !queue.WentOnTo(path, RepeatsAll, IsShuffling)) return;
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
            RecordPlayed(props, streaming.Find(path));
            RefreshRecentlyPlayed();
        });
    }

    /// <summary>
    /// Has a streaming service get ready for a song the listener seems about to play. Only while nothing is playing: after
    /// that, the song that comes next is the one that is prepared.
    /// </summary>
    internal void PrepareFirst(string path)
    {
        if (disposed || HasMedia || IsBusy || !StreamingItemRef.TryParse(path, out var song) || song.QueuePath is not { } queued) return;
        foreach (var engine in streamingPlayback)
        {
            if (!engine.Plays(queued)) continue;
            // Its player may have been closed while it was not needed, or never have been opened.
            (engine as IPlaybackWarmUp)?.WarmUp();
            (engine as INextItemPlayback)?.PrepareNext(queued);
        }
    }

    private void UpdateNextPath()
    {
        var (nextPath, previousPath, laterPath) = queue.Upcoming(RepeatMode, IsShuffling, StopAfterCurrent);
        if (nextPath is not null)
            foreach (var engine in streamingPlayback)
                if (engine is INextItemPlayback preparing && engine.Plays(nextPath)) preparing.PrepareNext(nextPath);
        GiveSpotifyQueue(nextPath);

        if (playback is not MpvPlaybackService mpv) return;
        mpv.SetNextPath(nextPath);

        mpv.PreloadTrack(previousPath);

        if (!string.IsNullOrEmpty(nextPath) && MediaSource.IsStream(nextPath))
        {
            if (streaming.Find(nextPath) is null) _ = PreloadStreamMetadataAsync(nextPath);
            // Once the next track's stream is extracted it can be queued in mpv, so it plays on
            // without a gap and Next switches to it at once.
            if (MediaSource.IsYouTubeMusic(nextPath) && streaming.CachedDirectAudio(nextPath) is null)
                _ = QueueNextStreamWhenReadyAsync(mpv, nextPath);
        }

        // The track after next as well, so two quick skips in a row still start at once.
        if (laterPath is not null) _ = streaming.PreparePlaybackAsync(laterPath);
    }

    private async Task QueueNextStreamWhenReadyAsync(MpvPlaybackService mpv, string path)
    {
        await streaming.PreparePlaybackAsync(path);
        dispatcher.Enqueue(() =>
        {
            if (disposed || streaming.CachedDirectAudio(path) is null) return;
            if (queue.Upcoming(RepeatMode, IsShuffling, StopAfterCurrent).Next == path) mpv.SetNextPath(path);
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
            var action = queue.TrackEndAction(RepeatMode, IsShuffling, StopAfterCurrent);
            StopAfterCurrent = false;
            switch (action)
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
    private static int SeekHoldSeconds => PlayerSettingsStore.Instance.Number(SettingKey.PlayerSeekHoldSeconds);

    [RelayCommand]
    private void SeekHoldBack() => SeekRelative(-SeekHoldSeconds * 1000.0);

    [RelayCommand]
    private void SeekHoldForward() => SeekRelative(SeekHoldSeconds * 1000.0);

    private bool showRemainingTime = PlayerSettingsStore.Instance.IsOn(SettingKey.PlayerTimeRemaining);

    private void OnSettingChanged(string key)
    {
        switch (key)
        {
            case SettingKey.PlayerTimeRemaining:
                showRemainingTime = PlayerSettingsStore.Instance.IsOn(key);
                Refresh();
                break;
            case SettingKey.PlayerVideoFill:
                FitMode = UsualFit;
                break;
            case SettingKey.PlayerPreviousRestarts:
                NotifyNavigation();
                break;
            case SettingKey.PrivacyRecentCount:
                RefreshRecentlyPlayed();
                break;
        }
    }

    private static VideoFitMode UsualFit => PlayerSettingsStore.Instance.IsOn(SettingKey.PlayerVideoFill) ? VideoFitMode.Fill : VideoFitMode.Fit;

    [RelayCommand]
    private void ToggleTimeDisplay()
    {
        PlayerSettingsStore.Instance.Put(SettingKey.PlayerTimeRemaining, !showRemainingTime);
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
        var starts = Array.ConvertAll(ChapterPositions, ratio => ratio * Duration);
        if (PlaybackPlan.ChapterJump(starts, playback.GetState().Position, direction > 0) is { } target) Seek(target);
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
            RefreshDisc();
            var slowRefreshDue = System.Diagnostics.Stopwatch.GetElapsedTime(lastSlowRefresh) >= TimeSpan.FromMilliseconds(1500);
            RefreshOnline(slowRefreshDue);
            if (pendingAutoResumeMs > 0 && state.IsSeekable && state.Duration > 0)
            {
                var target = pendingAutoResumeMs;
                pendingAutoResumeMs = 0;
                playback.Seek(Math.Min(target, state.Duration));
                state = playback.GetState();
                positionChanged = true;
            }
            Duration = Math.Max(1, state.Duration);
            if ((state.IsPlaying || positionChanged) && state.IsSeekable && state.Duration > 0)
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
                            if (CanUseAdvanced) advanced.WriteProperty("af", eqState.Filter);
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
                        if (!SubtitleTracks.SequenceEqual(subtitles)) SubtitleTracks = subtitles;
                        ChooseSubtitleRenderer(advanced);
                    }
                }
            }
            if (slowRefreshDue) lastSlowRefresh = System.Diagnostics.Stopwatch.GetTimestamp();
            if (CanSetVolume) SetProperty(ref volume, playback.Volume, nameof(Volume));
            if (!chaptersLoaded && CanUseAdvanced && playback is IAdvancedPlaybackService chapterService && Duration > 1)
            {
                chaptersLoaded = true;
                var chapters = chapterService.GetChapters(Duration);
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
    // Reads video-out-params, not video-params: while a stream is open but its first frame is still on the way,
    // mpv reports video-params/aspect as a property that does not exist rather than one with no value yet.
    private static double ReadVideoAspect(IAdvancedPlaybackService service)
    {
        return VideoAspectRules.Resolve(
            MpvValues.ParsePositive(service.ReadProperty("dwidth")),
            MpvValues.ParsePositive(service.ReadProperty("dheight")),
            MpvValues.ParsePositive(service.ReadProperty("video-out-params/rotate")),
            MpvValues.ParsePositive(service.ReadProperty("video-out-params/aspect")));
    }

    private void OnVideoSizeChanged(object? sender, (int Width, int Height) size) =>
        dispatcher.Enqueue(() =>
        {
            if (Properties?.IsVideo == true) VideoSizeReady?.Invoke(this, new VideoSize(size.Width, size.Height));
        });

    // True when the video's aspect matches the area, so no letterbox or pillarbox bars show.
    public bool VideoFitsArea(double areaWidth, double areaHeight) =>
        IsSphericalVideo || PlaybackTiming.VideoFitsArea(VideoAspect, areaWidth, areaHeight);

    /// <summary>The liveliest colour in the playing song's artwork. Null for a video, or a song without a colour to go by.</summary>
    [ObservableProperty]
    public partial Windows.UI.Color? ArtworkColour { get; set; }

    // The last song's colour stays until the next one is known, so the tint goes straight from one to the other.
    private async Task UpdateArtworkColourAsync(MediaProperties? media)
    {
        Windows.UI.Color? colour = null;
        if (media is { IsVideo: false })
            (colour, _) = await ArtistArtColor.ExtractMediaAccentAsync(media, cacheVideoThumbnails: false, PlayerSettingsStore.Instance.CacheAlbumArt);
        dispatcher.Enqueue(() => { if (HasSamePicture(Properties, media)) ArtworkColour = colour; });
    }

    private static bool HasSamePicture(MediaProperties? one, MediaProperties? other) =>
        one?.Path == other?.Path && one?.IsVideo == other?.IsVideo && ReferenceEquals(one?.AlbumArt, other?.AlbumArt);

    partial void OnPropertiesChanged(MediaProperties? oldValue, MediaProperties? newValue)
    {
        // A streamed song's details come in one by one.
        if (HasSamePicture(oldValue, newValue)) return;
        AccentColourService.UpdateFromMedia(newValue);
        Run(() => UpdateArtworkColourAsync(newValue));
        VisualiserPalette.Apply(newValue?.AlbumArt);
    }

    partial void OnPropertiesChanged(MediaProperties? value)
    {
        UpdateAnimatedArtwork(value);
        FollowCanvas();
        // The last song's pictures and lyrics have just been let go.
        MemoryTrimmer.TrimSoon();
        AudioTracks = Array.Empty<PlaybackTrack>();
        SubtitleTracks = Array.Empty<PlaybackTrack>();
        SecondarySubtitleText = "";
        Disc = null;
        IsMuted = false;
        AspectOverride = "-1";
        chaptersLoaded = false;
        slowMetadataInitialized = false;
        ChapterPositions = Array.Empty<double>();
        Chapters = Array.Empty<ChapterItem>();
        CurrentChapter = null;
        AvailableFeatures = PlaybackRequirement.None;
        // A title or picture that comes in later must not turn the view back to the front.
        if ((value?.Path, value?.SphereLayout) != sphereSource)
        {
            sphereSource = (value?.Path, value?.SphereLayout);
            SelectSphereLayout(value?.SphereLayout);
        }
        OnPropertyChanged(nameof(AlbumArtVisibility));
        OnPropertyChanged(nameof(NowPlayingService));
    }

    /// <summary>
    /// The streaming service whose logo goes on the artwork. A song found somewhere else on the web (a YouTube upload,
    /// a radio stream) has no logo to show, so it counts as local, which shows none.
    /// </summary>
    internal LibraryItemSource NowPlayingService =>
        Properties?.Path is { Length: > 0 } path && LibraryHubEntries.SourceOfPath(path) is var source and not LibraryItemSource.Online
            ? source
            : LibraryItemSource.Local;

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

    public bool CanOpenAlbumProperties => ExtensionRegistry.CanOpenAlbumProperties;

    public async Task OpenAlbumPropertiesAsync(IReadOnlyList<string> paths) => await ExtensionRegistry.OpenAlbumPropertiesAsync(paths);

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

    public Task<string?> FindAppleMusicArtistUrlAsync(string artistName) => StreamingShell.Client.ArtistUrlAsync(artistName);

    public Task<string?> FindAppleMusicAlbumUrlAsync(string albumTitle, string artistName) => StreamingShell.Client.AlbumUrlAsync(albumTitle, artistName);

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
            blocked = await Task.Run(() => CoreFiles.MoveToBin(list));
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
        add => PlaylistStore.Instance.Changed += value;
        remove => PlaylistStore.Instance.Changed -= value;
    }

    public async Task<string?> PickPlaylistToImportAsync()
    {
        var paths = await picker.PickFilesAsync(Rise.App.Player.SavedPlaylists.Extensions);
        return paths.Count == 0 ? null : paths[0];
    }

    public Task<string?> PickPlaylistSaveLocationAsync(string suggestedName) =>
        picker.PickSaveFileAsync(suggestedName, PlaylistSaveChoices);

    public async Task<string?> PickPlaylistCoverAsync()
    {
        var paths = await picker.PickFilesAsync(new[] { ".jpg", ".jpeg", ".png", ".bmp", ".webp" });
        return paths.Count > 0 ? paths[0] : null;
    }

    public Task<SavedPlaylist?> SetPlaylistCoverAsync(SavedPlaylist playlist, string? sourcePath) =>
        WithPlaylistsAsync<SavedPlaylist?>(playlists => playlists.SetCover(playlist, sourcePath), null, "Vm_Playlist_Edit_Failed.Text");

    public Task<SavedPlaylist?> SetPlaylistDescriptionAsync(SavedPlaylist playlist, string? description) =>
        WithPlaylistsAsync<SavedPlaylist?>(playlists => playlists.SetDescription(playlist, description), null, "Vm_Playlist_Edit_Failed.Text");

    // Files are read and written off the UI thread. A failure is shown, and gives the fallback.
    private async Task<T> WithPlaylistsAsync<T>(Func<SavedPlaylists, T> work, T fallback, string failedKey)
    {
        var answer = fallback;
        await GuardAsync(async () => answer = await Task.Run(() => work(PlaylistStore.Instance)), ex => Error = Strings.Format(failedKey, ex.Message));
        return answer;
    }

    private Task WithPlaylistsAsync(Action<SavedPlaylists> work, string failedKey) =>
        GuardAsync(() => Task.Run(() => work(PlaylistStore.Instance)), ex => Error = Strings.Format(failedKey, ex.Message));

    private Task EditEntriesAsync(SavedPlaylist playlist, Action<SavedPlaylists> work, string failedKey) => WithPlaylistsAsync(playlists =>
    {
        work(playlists);
        if (playlists.IsFavourites(playlist)) FavouritesStore.Reload();
    }, failedKey);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> PlaylistSaveChoices = new Dictionary<string, IReadOnlyList<string>>
    {
        ["M3U8 Playlist"] = new[] { ".m3u8" },
        ["M3U Playlist"] = new[] { ".m3u" },
        ["PLS Playlist"] = new[] { ".pls" },
        ["XSPF Playlist"] = new[] { ".xspf" },
    };

    // Creates a playlist file in the library's playlist folder and saves a reference to it.
    public async Task<SavedPlaylist?> CreatePlaylistAsync(NewPlaylist playlist, IReadOnlyList<PlaylistSong> songs)
    {
        FavouritesStore.Name(songs);
        var created = await WithPlaylistsAsync<CreatedPlaylist?>(playlists => playlists.Create(playlist, songs.ToArray()), null, "Vm_Playlist_Export_Failed.Text");
        if (created?.CoverProblem is { } problem) Error = Strings.Format("Vm_Playlist_Edit_Failed.Text", problem);
        return created?.Playlist;
    }

    // Appends tracks to an existing playlist file, skipping tracks it already contains. False after a failure, which is shown.
    public Task<bool> AddToPlaylistAsync(SavedPlaylist playlist, IReadOnlyList<PlaylistSong> songs)
    {
        FavouritesStore.Name(songs);
        return WithPlaylistsAsync(playlists =>
        {
            playlists.Append(playlist, songs.ToArray());
            if (playlists.IsFavourites(playlist)) FavouritesStore.Reload();
            return true;
        }, false, "Vm_Playlist_Export_Failed.Text");
    }

    // An unreadable or empty playlist is not saved.
    public async Task<SavedPlaylist?> ImportPlaylistAsync(string playlistPath)
    {
        var (isRead, imported) = await WithPlaylistsAsync<(bool, SavedPlaylist?)>(playlists => (true, playlists.Import(playlistPath)), default, "Vm_Playlist_Import_Failed.Text");
        if (isRead && imported is null) Error = Strings.Get("Vm_Playlist_Empty.Text");
        return imported;
    }

    public Task<IReadOnlyList<string>> LoadPlaylistEntriesAsync(SavedPlaylist playlist) =>
        WithPlaylistsAsync<IReadOnlyList<string>>(playlists => playlists.Entries(playlist), Array.Empty<string>(), "Vm_Playlist_Import_Failed.Text");

    // Each playlist's number of tracks, and their running time as far as the library knows it.
    public async Task<IReadOnlyList<PlaylistSummary>> LoadPlaylistSummariesAsync()
    {
        var indexer = LibraryIndexer;
        var summaries = await WithPlaylistsAsync(playlists => playlists.Summaries(indexer.Index), Array.Empty<PlaylistSummary>(), "Vm_Playlist_Import_Failed.Text");
        if (summaries.LastOrDefault(summary => summary.Problem is not null)?.Problem is { } problem)
            Error = Strings.Format("Vm_Playlist_Import_Failed.Text", problem);
        return summaries;
    }

    // Removes only the saved reference. The playlist file stays on disk.
    public void RemoveSavedPlaylist(SavedPlaylist playlist) => ReportFailure(() => PlaylistStore.Instance.Remove(playlist), "Vm_Playlist_Remove_Failed.Text");

    public void RenameSavedPlaylist(SavedPlaylist playlist, string name) => ReportFailure(() => PlaylistStore.Instance.Rename(playlist, name), "Vm_Playlist_Rename_Failed.Text");

    // Writes a copy of the playlist's entries to a new file. The format follows the chosen extension.
    public Task ExportPlaylistAsync(SavedPlaylist playlist, string destinationPath) =>
        WithPlaylistsAsync(playlists => playlists.Export(playlist, destinationPath), "Vm_Playlist_Export_Failed.Text");

    // Moves one entry by offset places (-1 up, +1 down). Out-of-range moves are ignored.
    public Task MovePlaylistEntryAsync(SavedPlaylist playlist, int index, int offset) =>
        EditEntriesAsync(playlist, playlists => playlists.MoveEntry(playlist, index, offset), "Vm_Playlist_Edit_Failed.Text");

    public Task RemovePlaylistEntryAsync(SavedPlaylist playlist, int index) =>
        EditEntriesAsync(playlist, playlists => playlists.RemoveEntry(playlist, index), "Vm_Playlist_Edit_Failed.Text");

    public async Task OpenRecentAsync(RecentlyPlayedItem item)
    {
        if (MediaSource.IsOnline(item.Path))
        {
            // What it is called, unless that is still only its address.
            if (item.ArtworkUrl is not null && streaming.Find(item.Path) is null)
                streaming.Register(item.Path, new RemoteTrackInfo(item.Title, item.Artist, item.Album, item.ArtworkUrl));
            await OpenAsync(new[] { item.Path }, scanFolder: false);
            return;
        }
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
        OnPropertyChanged(nameof(IsOnSpotify));
        NotifyDevice();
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
                engine.Volume = volume;
                engine.IsMuted = IsMuted;
            });
        if (engine is ISpeedPlayback speeded) speeded.SetSpeed(PlaybackSpeed, IsPitchPreserved);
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
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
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
        StreamingShell.Client.SongSentHere -= OnSongSentHere;
        StreamingShell.Client.SpotifyDevicesChanged -= OnSpotifyDevicesChanged;
        StreamingShell.Client.SpotifyQueueChanged -= OnSpotifyQueueChanged;
        StreamingShell.Client.PlayerChanged -= OnPlayerChanged;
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
