using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;

namespace Rise.App.Player.Services;

// The app's IPlayerSettings. Forwards each preference to the static PlayerSettings store.
internal sealed class PlayerSettingsStore : IPlayerSettings
{
    public static PlayerSettingsStore Instance { get; } = new();

    private PlayerSettingsStore()
    {
    }

    public bool CrossfadeEnabled
    {
        get => PlayerSettings.LoadCrossfadeEnabled();
        set => PlayerSettings.SaveCrossfadeEnabled(value);
    }

    public int CrossfadeSeconds
    {
        get => PlayerSettings.LoadCrossfadeSeconds();
        set => PlayerSettings.SaveCrossfadeSeconds(value);
    }

    public int SeekBackSeconds
    {
        get => PlayerSettings.LoadSeekBackSeconds();
        set => PlayerSettings.SaveSeekBackSeconds(value);
    }

    public int SeekForwardSeconds
    {
        get => PlayerSettings.LoadSeekForwardSeconds();
        set => PlayerSettings.SaveSeekForwardSeconds(value);
    }

    public bool EmbedExternalSubtitles
    {
        get => PlayerSettings.LoadEmbedExternalSubtitles();
        set => PlayerSettings.SaveEmbedExternalSubtitles(value);
    }

    public string AudioDevice
    {
        get => PlayerSettings.LoadAudioDevice();
        set => PlayerSettings.SaveAudioDevice(value);
    }

    public string CdRipFormat
    {
        get => PlayerSettings.LoadCdRipFormat();
        set => PlayerSettings.SaveCdRipFormat(value);
    }

    public int CdRipBitrate
    {
        get => PlayerSettings.LoadCdRipBitrate();
        set => PlayerSettings.SaveCdRipBitrate(value);
    }

    public bool StreamingEnabled
    {
        get => PlayerSettings.LoadStreamingEnabled();
        set => PlayerSettings.SaveStreamingEnabled(value);
    }

    public string StreamQuality
    {
        get => PlayerSettings.LoadStreamQuality();
        set => PlayerSettings.SaveStreamQuality(value);
    }

    public bool BrowserCookies
    {
        get => PlayerSettings.LoadBrowserCookies();
        set => PlayerSettings.SaveBrowserCookies(value);
    }

    public IReadOnlyList<QueueTab> QueueTabs
    {
        get => PlayerSettings.LoadQueueTabs();
        set => PlayerSettings.SaveQueueTabs(value);
    }

    public bool SmartVolume
    {
        get => PlayerSettings.LoadSmartVolume();
        set => PlayerSettings.SaveSmartVolume(value);
    }

    public bool SmartQueue
    {
        get => PlayerSettings.LoadSmartQueue();
        set => PlayerSettings.SaveSmartQueue(value);
    }

    public bool FusedLibrary
    {
        get => PlayerSettings.LoadFusedLibrary();
        set => PlayerSettings.SaveFusedLibrary(value);
    }

    public SubtitleStyle SubtitleStyle
    {
        get => PlayerSettings.LoadSubtitleStyle();
        set => PlayerSettings.SaveSubtitleStyle(value);
    }

    public ElementTheme Theme
    {
        get => PlayerSettings.LoadTheme();
        set => PlayerSettings.SaveTheme(value);
    }

    public string VisualiserColourSource
    {
        get => PlayerSettings.LoadVisualiserColourSource();
        set => PlayerSettings.SaveVisualiserColourSource(value);
    }

    public (bool ShowMenu, bool ShowProperties, bool ShowConvert) AmmContextMenu
    {
        get => PlayerSettings.LoadAmmContextMenu();
        set => PlayerSettings.SaveAmmContextMenu(value.ShowMenu, value.ShowProperties, value.ShowConvert);
    }

    public List<string> CustomVisualiserColours
    {
        get => PlayerSettings.LoadCustomVisualiserColours();
        set => PlayerSettings.SaveCustomVisualiserColours(value);
    }

    public string Language => PlayerSettings.LoadLanguage();

    public void SaveLanguage(string tag) => PlayerSettings.SaveLanguage(tag);

    public void SaveCustomVisualiserColours(IEnumerable<string> colours) =>
        PlayerSettings.SaveCustomVisualiserColours(colours);

    public void SaveAmmContextMenu(bool showMenu, bool showProperties, bool showConvert) =>
        PlayerSettings.SaveAmmContextMenu(showMenu, showProperties, showConvert);

    public event Action<ElementTheme>? AppThemeChanged
    {
        add => PlayerSettings.AppThemeChanged += value;
        remove => PlayerSettings.AppThemeChanged -= value;
    }

    public event Action<bool>? NoticePositionChanged
    {
        add => PlayerSettings.NoticePositionChanged += value;
        remove => PlayerSettings.NoticePositionChanged -= value;
    }

    public event Action? SidebarLayoutChanged
    {
        add => PlayerSettings.SidebarLayoutChanged += value;
        remove => PlayerSettings.SidebarLayoutChanged -= value;
    }

    public event Action? InternetArtistArtChanged
    {
        add => PlayerSettings.InternetArtistArtChanged += value;
        remove => PlayerSettings.InternetArtistArtChanged -= value;
    }

    public event Action? WindowGlazeChanged
    {
        add => PlayerSettings.WindowGlazeChanged += value;
        remove => PlayerSettings.WindowGlazeChanged -= value;
    }

    public event Action<string>? HubMaterialChanged
    {
        add => PlayerSettings.HubMaterialChanged += value;
        remove => PlayerSettings.HubMaterialChanged -= value;
    }

    public event Action<bool>? AdaptiveAppThemeChanged
    {
        add => PlayerSettings.AdaptiveAppThemeChanged += value;
        remove => PlayerSettings.AdaptiveAppThemeChanged -= value;
    }

    public int MinCrossfadeSeconds => PlayerSettings.MinCrossfadeSeconds;
    public int MaxCrossfadeSeconds => PlayerSettings.MaxCrossfadeSeconds;

    public bool AdaptiveAppTheme { get => PlayerSettings.LoadAdaptiveAppTheme(); set => PlayerSettings.SaveAdaptiveAppTheme(value); }
    public string AccentColour { get => PlayerSettings.LoadAccentColour(); set => PlayerSettings.SaveAccentColour(value); }
    public bool AnimatedArt { get => PlayerSettings.LoadAnimatedArt(); set => PlayerSettings.SaveAnimatedArt(value); }
    public bool ArtistInfo { get => PlayerSettings.LoadArtistInfo(); set => PlayerSettings.SaveArtistInfo(value); }
    public bool AlbumInfo { get => PlayerSettings.LoadAlbumInfo(); set => PlayerSettings.SaveAlbumInfo(value); }
    public bool CacheAlbumArt { get => PlayerSettings.LoadCacheAlbumArt(); set => PlayerSettings.SaveCacheAlbumArt(value); }
    public bool CacheArtistArt { get => PlayerSettings.LoadCacheArtistArt(); set => PlayerSettings.SaveCacheArtistArt(value); }
    public bool CacheVideoThumbnails { get => PlayerSettings.LoadCacheVideoThumbnails(); set => PlayerSettings.SaveCacheVideoThumbnails(value); }
    public int ControlsDismissSeconds { get => PlayerSettings.LoadControlsDismissSeconds(); set => PlayerSettings.SaveControlsDismissSeconds(value); }
    public bool ControlsShowWhenPaused { get => PlayerSettings.LoadControlsShowWhenPaused(); set => PlayerSettings.SaveControlsShowWhenPaused(value); }
    public string HubMaterial { get => PlayerSettings.LoadHubMaterial(); set => PlayerSettings.SaveHubMaterial(value); }
    public bool InternetArtistArt { get => PlayerSettings.LoadInternetArtistArt(); set => PlayerSettings.SaveInternetArtistArt(value); }
    public bool NoticeAtBottom { get => PlayerSettings.LoadNoticeAtBottom(); set => PlayerSettings.SaveNoticeAtBottom(value); }
    public int NoticeTimeoutSeconds { get => PlayerSettings.LoadNoticeTimeoutSeconds(); set => PlayerSettings.SaveNoticeTimeoutSeconds(value); }
    public bool PlaybackPositionHistory { get => PlayerSettings.LoadPlaybackPositionHistory(); set => PlayerSettings.SavePlaybackPositionHistory(value); }
    public bool ShowRecentMedia { get => PlayerSettings.LoadShowRecentMedia(); set => PlayerSettings.SaveShowRecentMedia(value); }
    public bool SimilarArtists { get => PlayerSettings.LoadSimilarArtists(); set => PlayerSettings.SaveSimilarArtists(value); }
    public bool StartInContentHub { get => PlayerSettings.LoadStartInContentHub(); set => PlayerSettings.SaveStartInContentHub(value); }
    public int VolumeBoostPercent { get => PlayerSettings.LoadVolumeBoostPercent(); set => PlayerSettings.SaveVolumeBoostPercent(value); }
    public bool WindowGlazeEnabled { get => PlayerSettings.LoadWindowGlazeEnabled(); set => PlayerSettings.SaveWindowGlazeEnabled(value); }
    public int WindowGlazeOpacity { get => PlayerSettings.LoadWindowGlazeOpacity(); set => PlayerSettings.SaveWindowGlazeOpacity(value); }
    public int AcrylicOpacity { get => PlayerSettings.LoadAcrylicOpacity(); set => PlayerSettings.SaveAcrylicOpacity(value); }
    public string AutoResize { get => PlayerSettings.LoadAutoResize(); set => PlayerSettings.SaveAutoResize(value); }
    public (string AudioLanguages, string SubtitleLanguages) PreferredTrackLanguages
    {
        get => PlayerSettings.LoadPreferredTrackLanguages();
        set => PlayerSettings.SavePreferredTrackLanguages(value.AudioLanguages, value.SubtitleLanguages);
    }
    public List<SidebarSection> SidebarLayout { get => PlayerSettings.LoadSidebarLayout(); set => PlayerSettings.SaveSidebarLayout(value); }

    public void NotifyInternetArtistArtChanged() => PlayerSettings.NotifyInternetArtistArtChanged();

    public bool IsComponentEnabled(string key) => PlayerSettings.IsComponentEnabled(key);

    public bool LoadAutoResume() => PlayerSettings.LoadAutoResume();
    public void SaveAutoResume(bool enabled) => PlayerSettings.SaveAutoResume(enabled);
    public bool LoadHasSeenWelcome() => PlayerSettings.LoadHasSeenWelcome();
    public void SaveHasSeenWelcome() => PlayerSettings.SaveHasSeenWelcome();
    public bool LoadTimeOnSeekBar() => PlayerSettings.LoadTimeOnSeekBar();
    public void SaveTimeOnSeekBar(bool enabled) => PlayerSettings.SaveTimeOnSeekBar(enabled);
    public bool LoadShuffleRepeatInQueue() => PlayerSettings.LoadShuffleRepeatInQueue();
    public void SaveShuffleRepeatInQueue(bool enabled) => PlayerSettings.SaveShuffleRepeatInQueue(enabled);
    public bool LoadUseAlbumArtVisualiserColors() => PlayerSettings.LoadUseAlbumArtVisualiserColors();
    public void SaveUseAlbumArtVisualiserColors(bool value) => PlayerSettings.SaveUseAlbumArtVisualiserColors(value);
    public bool LoadLyricsInternetFallback() => PlayerSettings.LoadLyricsInternetFallback();
    public void SaveLyricsInternetFallback(bool value) => PlayerSettings.SaveLyricsInternetFallback(value);
    public bool LoadLyricsLrclib() => PlayerSettings.LoadLyricsLrclib();
    public void SaveLyricsLrclib(bool value) => PlayerSettings.SaveLyricsLrclib(value);
    public bool LoadLyricsUnison() => PlayerSettings.LoadLyricsUnison();
    public void SaveLyricsUnison(bool value) => PlayerSettings.SaveLyricsUnison(value);
    public bool LoadLyricsEmbed() => PlayerSettings.LoadLyricsEmbed();
    public void SaveLyricsEmbed(bool value) => PlayerSettings.SaveLyricsEmbed(value);
    public double LoadSidebarWidth(double fallback) => PlayerSettings.LoadSidebarWidth(fallback);
    public void SaveSidebarWidth(double width) => PlayerSettings.SaveSidebarWidth(width);
    public bool LoadSidebarPinned() => PlayerSettings.LoadSidebarPinned();
    public void SaveSidebarPinned(bool pinned) => PlayerSettings.SaveSidebarPinned(pinned);
    public double LoadContentHubSidebarWidth(double fallback) => PlayerSettings.LoadContentHubSidebarWidth(fallback);
    public void SaveContentHubSidebarWidth(double width) => PlayerSettings.SaveContentHubSidebarWidth(width);
    public string? LoadTransportLayout() => PlayerSettings.LoadTransportLayout();
    public void SaveTransportLayout(string layout) => PlayerSettings.SaveTransportLayout(layout);
    public TransportLayoutPreset LoadTransportPreset() => PlayerSettings.LoadTransportPreset();
    public void SaveTransportPreset(TransportLayoutPreset preset) => PlayerSettings.SaveTransportPreset(preset);
    public List<string> LoadLibraryFolders() => PlayerSettings.LoadLibraryFolders();
    public void SaveLibraryFolders(List<string> folders) => PlayerSettings.SaveLibraryFolders(folders);
    public Rise.Library.Native.ResumeStart LoadResumeStart(string path) => PlayerSettings.LoadResumeStart(path);
    public void UpdateResumePosition(string path, long positionMs, long durationMs) => PlayerSettings.UpdateResumePosition(path, positionMs, durationMs);
    public void ClearResumePositions(string? path = null) => PlayerSettings.ClearResumePositions(path);
    public (int Width, int Height)? LoadWindowSize() => PlayerSettings.LoadWindowSize();
    public void SaveWindowSize(int width, int height) => PlayerSettings.SaveWindowSize(width, height);

    public (AudioVisualisation Visualisation, bool VisualiserMode) LoadVisualisation() => PlayerSettings.Load();
    public void SaveVisualisation(AudioVisualisation visualisation, bool visualiserMode) => PlayerSettings.Save(visualisation, visualiserMode);
    public int LoadVolume() => PlayerSettings.LoadVolume();
    public string LoadLanguage() => PlayerSettings.LoadLanguage();
    public (string AudioLanguages, string SubtitleLanguages) LoadPreferredTrackLanguages() => PlayerSettings.LoadPreferredTrackLanguages();
    public string LoadVisualiserColourSource() => PlayerSettings.LoadVisualiserColourSource();
    public List<string> LoadCustomVisualiserColours() => PlayerSettings.LoadCustomVisualiserColours();
    public int LoadVolumeBoostPercent() => PlayerSettings.LoadVolumeBoostPercent();
    public int LoadCrossfadeSeconds() => PlayerSettings.LoadCrossfadeSeconds();
    public bool LoadCrossfadeEnabled() => PlayerSettings.LoadCrossfadeEnabled();
    public SubtitleStyle LoadSubtitleStyle() => PlayerSettings.LoadSubtitleStyle();
    public int LoadNoticeTimeoutSeconds() => PlayerSettings.LoadNoticeTimeoutSeconds();
    public ElementTheme LoadTheme() => PlayerSettings.LoadTheme();
    public string LoadAutoResize() => PlayerSettings.LoadAutoResize();
    public List<SidebarSection> LoadSidebarLayout() => PlayerSettings.LoadSidebarLayout();
    public void SaveSidebarLayout(List<SidebarSection> sections) => PlayerSettings.SaveSidebarLayout(sections);
    public void SaveVolume(int volume) => PlayerSettings.SaveVolume(volume);
    public bool LoadNoticeAtBottom() => PlayerSettings.LoadNoticeAtBottom();
    public bool LoadStartInContentHub() => PlayerSettings.LoadStartInContentHub();
    public bool LoadCacheAlbumArt() => PlayerSettings.LoadCacheAlbumArt();
    public bool LoadControlsShowWhenPaused() => PlayerSettings.LoadControlsShowWhenPaused();
    public int LoadControlsDismissSeconds() => PlayerSettings.LoadControlsDismissSeconds();
    public string LoadAudioDevice() => PlayerSettings.LoadAudioDevice();
    public string LoadStreamQuality() => PlayerSettings.LoadStreamQuality();
    public bool LoadBrowserCookies() => PlayerSettings.LoadBrowserCookies();
    public (bool ShowMenu, bool ShowProperties, bool ShowConvert) LoadAmmContextMenu() => PlayerSettings.LoadAmmContextMenu();
    }