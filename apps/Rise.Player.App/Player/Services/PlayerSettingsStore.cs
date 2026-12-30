using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.UI.Xaml;
using Rise.Library.Native;
using Windows.Storage;

namespace Rise.App.Player.Services;

// The app's settings, kept in the core's settings file. The core holds the name, default and limits of each. Reads and writes never
// fail, so a damaged or unavailable file never stops the app from starting.
internal sealed class PlayerSettingsStore : IPlayerSettings
{
    private const string LogFile = "settings.log";

    internal const string AccentColourAdaptive = "Adaptive";
    internal const string AccentColourAlbumArt = "AlbumArt";
    internal const string AccentColourSystem = "System";

    // Opened on first use; the first run imports what earlier builds kept in LocalSettings.
    private static readonly Lazy<RiseSettings> file = new(OpenFile, LazyThreadSafetyMode.ExecutionAndPublication);

    public static PlayerSettingsStore Instance { get; } = new();

    internal static RiseSettings File => file.Value;

    private static readonly SettingRule crossfade = SettingRule.Of(SettingKey.PlayerCrossfadeSeconds);

    internal static string DefaultCustomColour { get; } = SettingRule.Of(SettingKey.PlayerCustomVisualiserColours).Default[0].GetString()!;

    internal static string DefaultHubMaterial { get; } = SettingRule.Of(SettingKey.HubMaterial).Default.GetString()!;

    internal static int DefaultSeekBackSeconds { get; } = SettingRule.Of(SettingKey.PlayerSeekBackSeconds).Default.GetInt32();

    internal static int DefaultSeekForwardSeconds { get; } = SettingRule.Of(SettingKey.PlayerSeekForwardSeconds).Default.GetInt32();

    public int MinCrossfadeSeconds => crossfade.Min!.Value;

    public int MaxCrossfadeSeconds => crossfade.Max!.Value;

    private PlayerSettingsStore()
    {
    }

    /// <summary>Raised with the key of every setting that was stored.</summary>
    public event Action<string>? Changed;
    public event Action<bool>? NoticePositionChanged;
    public event Action? SidebarLayoutChanged;
    public event Action? InternetArtistArtChanged;
    public event Action? WindowGlazeChanged;
    public event Action<string>? HubMaterialChanged;
    public event Action<int>? AcrylicOpacityChanged;
    public event Action<string>? AccentColourChanged;
    public event Action<bool>? AdaptiveAppThemeChanged;
    // Each open window (shell, content hub, settings) applies the theme to its own root.
    public event Action<ElementTheme>? AppThemeChanged;

    public bool CrossfadeEnabled { get => Bool(SettingKey.PlayerCrossfadeEnabled); set => Write(SettingKey.PlayerCrossfadeEnabled, value); }
    public bool SmartVolume { get => Bool(SettingKey.PlayerSmartVolume); set => Write(SettingKey.PlayerSmartVolume, value); }
    public bool EmbedExternalSubtitles { get => Bool(SettingKey.PlayerSubtitlesEmbedExternal); set => Write(SettingKey.PlayerSubtitlesEmbedExternal, value); }
    // When on, similar songs join the end of the queue as its last song starts.
    public bool SmartQueue { get => Bool(SettingKey.PlayerStreamSmartQueue); set => Write(SettingKey.PlayerStreamSmartQueue, value); }
    // When on, the songs saved in the signed-in streaming service join the library's pages and search.
    // Master switch for link and online stream playback. Off blocks all streaming features.
    public bool StreamingEnabled { get => Bool(SettingKey.PlayerStreamEnabled); set => Write(SettingKey.PlayerStreamEnabled, value); }
    // When on, yt-dlp reads cookies from the installed Edge browser so signed-in streams work.
    public bool BrowserCookies { get => Bool(SettingKey.PlayerStreamBrowserCookies); set => Write(SettingKey.PlayerStreamBrowserCookies, value); }
    // Animated album and artist art from Apple Music. Only applies when internet artist art is on.
    public bool AnimatedArt { get => Bool(SettingKey.LibraryAnimatedArt); set => Write(SettingKey.LibraryAnimatedArt, value); }
    // The city whose concerts are shown, as "gb:Glasgow"; empty for wherever the computer is.
    public string ConcertCity { get => Text(SettingKey.StreamingConcertCity); set => Write(SettingKey.StreamingConcertCity, value); }
    // These three read as off while the master internet switch is.
    public bool ArtistInfo { get => Bool(SettingKey.InternetArtistInfo); set => Write(SettingKey.InternetArtistInfo, value); }
    public bool AlbumInfo { get => Bool(SettingKey.InternetAlbumInfo); set => Write(SettingKey.InternetAlbumInfo, value); }
    public bool SimilarArtists { get => Bool(SettingKey.InternetSimilarArtists); set => Write(SettingKey.InternetSimilarArtists, value); }
    // Caching writes art to disk so it isn't fetched again. Turning it off only stops new files being written.
    public bool CacheAlbumArt { get => Bool(SettingKey.LibraryCacheAlbumArt); set => Write(SettingKey.LibraryCacheAlbumArt, value); }
    public bool CacheArtistArt { get => Bool(SettingKey.LibraryCacheArtistArt); set => Write(SettingKey.LibraryCacheArtistArt, value); }
    public bool CacheVideoThumbnails { get => Bool(SettingKey.LibraryCacheVideoThumbnails); set => Write(SettingKey.LibraryCacheVideoThumbnails, value); }
    public bool ControlsShowWhenPaused { get => Bool(SettingKey.PlayerControlsShowWhenPaused); set => Write(SettingKey.PlayerControlsShowWhenPaused, value); }
    public bool PlaybackPositionHistory { get => Bool(SettingKey.PrivacyPlaybackPositionHistory); set => Write(SettingKey.PrivacyPlaybackPositionHistory, value); }
    public bool ShowRecentMedia { get => Bool(SettingKey.PrivacyShowRecentMedia); set => Write(SettingKey.PrivacyShowRecentMedia, value); }
    // When on, launching the app opens the content hub instead of the player.
    public bool StartInContentHub { get => Bool(SettingKey.PlayerStartInContentHub); set => Write(SettingKey.PlayerStartInContentHub, value); }
    public bool AutoResume { get => Bool(SettingKey.PlayerResumeAuto); set => Write(SettingKey.PlayerResumeAuto, value); }
    public bool HasSeenWelcome { get => Bool(SettingKey.PlayerHasSeenWelcome); set => Write(SettingKey.PlayerHasSeenWelcome, value); }
    public bool TimeOnSeekBar { get => Bool(SettingKey.PlayerTimeOnSeekBar); set => Write(SettingKey.PlayerTimeOnSeekBar, value); }
    // When off, shuffle and repeat move to the now-playing bar as ordinary controls.
    public bool ShuffleRepeatInQueue { get => Bool(SettingKey.PlayerShuffleRepeatInQueue); set => Write(SettingKey.PlayerShuffleRepeatInQueue, value); }
    public bool LyricsInternetFallback { get => Bool(SettingKey.LyricsInternetFallback); set => Write(SettingKey.LyricsInternetFallback, value); }
    public bool LyricsLrclib { get => Bool(SettingKey.LyricsLrclib); set => Write(SettingKey.LyricsLrclib, value); }
    public bool LyricsUnison { get => Bool(SettingKey.LyricsUnison); set => Write(SettingKey.LyricsUnison, value); }
    public bool LyricsEmbed { get => Bool(SettingKey.LyricsEmbedFound); set => Write(SettingKey.LyricsEmbedFound, value); }
    public bool SidebarPinned { get => Bool(SettingKey.PlayerSidebarPinned); set => Write(SettingKey.PlayerSidebarPinned, value); }

    public int CrossfadeSeconds { get => Int(SettingKey.PlayerCrossfadeSeconds); set => Write(SettingKey.PlayerCrossfadeSeconds, value); }
    public int SeekBackSeconds { get => Int(SettingKey.PlayerSeekBackSeconds); set => Write(SettingKey.PlayerSeekBackSeconds, value); }
    public int SeekForwardSeconds { get => Int(SettingKey.PlayerSeekForwardSeconds); set => Write(SettingKey.PlayerSeekForwardSeconds, value); }
    public int CdRipBitrate { get => Int(SettingKey.CdRipBitrate); set => Write(SettingKey.CdRipBitrate, value); }
    // Seconds the on-screen controls stay up after the last interaction; 0 keeps them until the pointer leaves.
    public int ControlsDismissSeconds { get => Int(SettingKey.PlayerControlsDismissSeconds); set => Write(SettingKey.PlayerControlsDismissSeconds, value); }
    // Seconds before a notice goes away; 0 keeps notices until they are closed.
    public int NoticeTimeoutSeconds { get => Int(SettingKey.PlayerNoticeTimeoutSeconds); set => Write(SettingKey.PlayerNoticeTimeoutSeconds, value); }
    public int Volume { get => Int(SettingKey.PlayerVolume); set => Write(SettingKey.PlayerVolume, value); }
    // Extra gain above 100%, in steps of 25.
    public int VolumeBoostPercent { get => Int(SettingKey.PlayerVolumeBoostPercent); set => Write(SettingKey.PlayerVolumeBoostPercent, value); }

    // mpv device name, such as "wasapi/{guid}". Empty means mpv's default output device.
    public string AudioDevice { get => Text(SettingKey.PlayerAudioDevice); set => Write(SettingKey.PlayerAudioDevice, value); }
    public string CdRipFormat { get => Text(SettingKey.CdRipFormat); set => Write(SettingKey.CdRipFormat, value); }
    // "auto", "1080", "720" or "audio".
    public string StreamQuality { get => Text(SettingKey.PlayerStreamQuality); set => Write(SettingKey.PlayerStreamQuality, value); }
    // "AlbumArt", "SystemAccent", "BuiltIn" or "Custom".
    public string VisualiserColourSource { get => Text(SettingKey.PlayerVisualiserColourSource); set => Write(SettingKey.PlayerVisualiserColourSource, value); }
    /// <summary>See <see cref="Services.VisualiserTweaks"/>.</summary>
    public string VisualiserTweaks { get => Text(SettingKey.PlayerVisualiserTweaks); set => Write(SettingKey.PlayerVisualiserTweaks, value); }
    public string Language { get => Text(SettingKey.AppLanguage); set => Write(SettingKey.AppLanguage, value); }
    // "never", "always" or "launch".
    public string AutoResize { get => Text(SettingKey.PlayerVideoAutoResize); set => Write(SettingKey.PlayerVideoAutoResize, value); }

    public bool NoticeAtBottom
    {
        get => Bool(SettingKey.PlayerNoticeAtBottom);
        set => Write(SettingKey.PlayerNoticeAtBottom, value);
    }

    public bool InternetArtistArt
    {
        get => Bool(SettingKey.InternetArtistArt);
        set => Write(SettingKey.InternetArtistArt, value);
    }

    public void NotifyInternetArtistArtChanged() => InternetArtistArtChanged?.Invoke();

    public ElementTheme Theme
    {
        get => Choice<ElementTheme>(SettingKey.AppTheme);
        set => Write(SettingKey.AppTheme, value.ToString());
    }

    // When on, artist and album pages switch the whole app theme to match their artwork colour, instead of only recolouring the page.
    public bool AdaptiveAppTheme
    {
        get => Bool(SettingKey.PlayerAdaptiveAppTheme);
        set => Write(SettingKey.PlayerAdaptiveAppTheme, value);
    }

    // One of the names above, or a colour.
    public string AccentColour
    {
        get => Text(SettingKey.PlayerAccentColour);
        set => Write(SettingKey.PlayerAccentColour, value);
    }

    public int WindowGlazeOpacity
    {
        get => Int(SettingKey.HubWindowGlazeOpacity);
        set => Write(SettingKey.HubWindowGlazeOpacity, value);
    }

    public string HubMaterial
    {
        get => Text(SettingKey.HubMaterial);
        set => Write(SettingKey.HubMaterial, value);
    }

    public int AcrylicOpacity
    {
        get => Int(SettingKey.HubAcrylicOpacity);
        set => Write(SettingKey.HubAcrylicOpacity, value);
    }

    // The core sees to it that every tab is there once.
    public IReadOnlyList<QueueTab> QueueTabs
    {
        get => Text(SettingKey.PlayerQueueTabs).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<QueueTab>).ToArray();
        set => Write(SettingKey.PlayerQueueTabs, string.Join(',', value));
    }

    // Which songs the library pages show while the fused library is on: all, this device's, or the streaming service's.
    public LibrarySourceFilter LibrarySourceFilter
    {
        get => (LibrarySourceFilter)Int(SettingKey.LibrarySourceFilter);
        set => Write(SettingKey.LibrarySourceFilter, (int)value);
    }

    public TransportLayoutPreset TransportPreset
    {
        get => Choice<TransportLayoutPreset>(SettingKey.PlayerTransportPreset);
        set => Write(SettingKey.PlayerTransportPreset, value.ToString());
    }

    // Empty until the user arranges the controls.
    public string TransportLayout { get => Text(SettingKey.PlayerTransportLayout); set => Write(SettingKey.PlayerTransportLayout, value); }

    /// <summary>"Custom" while the user's own keys are in use; "Default" otherwise.</summary>
    public string ShortcutPreset { get => Text(SettingKey.PlayerShortcutPreset); set => Write(SettingKey.PlayerShortcutPreset, value); }

    // Written by the shared core. Empty until the user changes a key.
    public string Shortcuts { get => Text(SettingKey.PlayerShortcuts); set => Write(SettingKey.PlayerShortcuts, value); }

    public (AudioVisualisation Visualisation, bool VisualiserMode) Visualisation
    {
        get
        {
            var chosen = Choice<AudioVisualisation>(SettingKey.PlayerVisualisation);
            // That one is no longer there to choose.
            if (chosen == AudioVisualisation.Alchemy) chosen = AudioVisualisation.Bars;
            return (chosen, Bool(SettingKey.PlayerVisualiserMode));
        }
        set
        {
            Write(SettingKey.PlayerVisualisation, value.Visualisation.ToString());
            Write(SettingKey.PlayerVisualiserMode, value.VisualiserMode);
        }
    }

    // Colours are on for every source except the built-in visualiser palette.
    public bool UseAlbumArtVisualiserColors
    {
        get => VisualiserColourSource != "BuiltIn";
        set => VisualiserColourSource = value ? "AlbumArt" : "BuiltIn";
    }

    // #RRGGBB values; the core caps the list and supplies the default colour when it is empty.
    public List<string> CustomVisualiserColours
    {
        get => List(SettingKey.PlayerCustomVisualiserColours);
        set => Write(SettingKey.PlayerCustomVisualiserColours, value);
    }

    public (bool ShowMenu, bool ShowProperties, bool ShowConvert) AmmContextMenu
    {
        get => (Bool(SettingKey.AmmShowContextMenu), Bool(SettingKey.AmmShowProperties), Bool(SettingKey.AmmShowConvert));
        set
        {
            Write(SettingKey.AmmShowContextMenu, value.ShowMenu);
            Write(SettingKey.AmmShowProperties, value.ShowProperties);
            Write(SettingKey.AmmShowConvert, value.ShowConvert);
        }
    }

    public SubtitleStyle SubtitleStyle
    {
        get => new(
            FontSize: Int(SettingKey.SubtitleFontSize),
            TextColour: Text(SettingKey.SubtitleTextColour),
            Outline: Bool(SettingKey.SubtitleOutline),
            OutlineColour: Text(SettingKey.SubtitleOutlineColour),
            OutlineSize: Int(SettingKey.SubtitleOutlineSize),
            ShadowDepth: Int(SettingKey.SubtitleShadowDepth),
            Background: Bool(SettingKey.SubtitleBackground),
            BackgroundColour: Text(SettingKey.SubtitleBackgroundColour),
            BackgroundOpacity: Int(SettingKey.SubtitleBackgroundOpacity),
            BottomMargin: Int(SettingKey.SubtitleBottomMargin),
            Padding: Int(SettingKey.SubtitlePadding),
            CornerRadius: Int(SettingKey.SubtitleCornerRadius),
            BlurRadius: Int(SettingKey.SubtitleBlurRadius),
            FontFamily: Text(SettingKey.SubtitleFontFamily));
        set
        {
            Write(SettingKey.SubtitleFontSize, value.FontSize);
            Write(SettingKey.SubtitleTextColour, value.TextColour);
            Write(SettingKey.SubtitleOutline, value.Outline);
            Write(SettingKey.SubtitleOutlineColour, value.OutlineColour);
            Write(SettingKey.SubtitleOutlineSize, value.OutlineSize);
            Write(SettingKey.SubtitleShadowDepth, value.ShadowDepth);
            Write(SettingKey.SubtitleBackground, value.Background);
            Write(SettingKey.SubtitleBackgroundColour, value.BackgroundColour);
            Write(SettingKey.SubtitleBackgroundOpacity, value.BackgroundOpacity);
            Write(SettingKey.SubtitleBottomMargin, value.BottomMargin);
            Write(SettingKey.SubtitlePadding, value.Padding);
            Write(SettingKey.SubtitleCornerRadius, value.CornerRadius);
            Write(SettingKey.SubtitleBlurRadius, value.BlurRadius);
            Write(SettingKey.SubtitleFontFamily, value.FontFamily);
        }
    }

    // Comma-separated language codes in preference order, for mpv's alang and slang. The system's region decides until the user does.
    public (string AudioLanguages, string SubtitleLanguages) PreferredTrackLanguages
    {
        get
        {
            var usual = CoreCall.Ask("settings.usualLanguages", new RiseArguments(), CoreCall.Json.String)!;
            return (Read(() => File.GetString(SettingKey.PlayerTracksPreferredAudio)) ?? usual,
                    Read(() => File.GetString(SettingKey.PlayerTracksPreferredSubtitles)) ?? usual);
        }
        set
        {
            Write(SettingKey.PlayerTracksPreferredAudio, value.AudioLanguages);
            Write(SettingKey.PlayerTracksPreferredSubtitles, value.SubtitleLanguages);
        }
    }

    // The widths and the size are null until the user changes them.
    public double? SidebarWidth { get => Length(SettingKey.PlayerSidebarWidth); set => Write(SettingKey.PlayerSidebarWidth, value ?? 0); }

    public double? ContentHubSidebarWidth { get => Length(SettingKey.PlayerContentHubSidebarWidth); set => Write(SettingKey.PlayerContentHubSidebarWidth, value ?? 0); }

    public (int Width, int Height)? WindowSize =>
        Length(SettingKey.WindowWidth) is { } width && Length(SettingKey.WindowHeight) is { } height ? ((int)width, (int)height) : null;

    public void SaveWindowSize(int width, int height)
    {
        Write(SettingKey.WindowWidth, width);
        Write(SettingKey.WindowHeight, height);
    }

    public List<SidebarSection> SidebarLayout
    {
        get => Player.SidebarLayout.Read(Text(SettingKey.PlayerSidebarLayout));
        set => Write(SettingKey.PlayerSidebarLayout, Player.SidebarLayout.Format(value));
    }

    // Until the user first saves the list, it is the system's own music and video folders.
    public List<string> LibraryFolders
    {
        get => Read(() => File.Get(SettingKey.PlayerLibraryFolders).ValueKind) == JsonValueKind.Array
            ? List(SettingKey.PlayerLibraryFolders)
            : [.. CoreCall.Ask("system.mediaFolders", new RiseArguments(), CoreCall.Json.StringArray)!];
        set => Write(SettingKey.PlayerLibraryFolders, value);
    }

    public bool IsComponentEnabled(string key) => Bool($"Component.{key}.Enabled");

    /// <summary>What a setting would be once this was stored: the nearest that fits it, or its default.</summary>
    internal static int Fit(string key, int value) =>
        CoreCall.Ask("settings.fit", CoreCall.With("key", key).Add("value", value, CoreCall.Json.Int32), CoreCall.Json.Int32);

    // Resume positions live in the settings file, with their rules (see RiseSettings.Resume*).
    public ResumeStart LoadResumeStart(string path) => Read(() => File.ResumeStart(path));

    public void UpdateResumePosition(string path, long positionMs, long durationMs) => Try(() => File.ResumeUpdate(path, positionMs, durationMs));

    public void ClearResumePositions(string? path = null) => Try(() => File.ResumeClear(path));

    /// <summary>How a page of the library was last shown; null when that is not known or not to be remembered. See <see cref="HubViews"/>.</summary>
    internal static string? ChosenView(string name) => Read(() => File.ChosenView(name));

    internal static void ChooseView(string name, string value) => Store(SettingKey.HubViews, () => File.ChooseView(name, value));

    // For the settings that nothing but their control and one place in the app knows of.
    internal bool IsOn(string key) => Bool(key);

    internal int Number(string key) => Int(key);

    internal string Choice(string key) => Text(key);

    internal void Put(string key, bool value) => Write(key, value);

    internal void Put(string key, int value) => Write(key, value);

    internal void Put(string key, string value) => Write(key, value);

    /// <summary>Forgets what was chosen, so these read as their defaults again.</summary>
    internal void Reset(IEnumerable<string> keys)
    {
        foreach (var key in keys) Store(key, () => File.Remove(key));
    }

    private static bool Bool(string key) => Read(() => File.GetBool(key)) ?? false;

    private static int Int(string key) => Read(() => File.GetInt(key)) ?? 0;

    private static string Text(string key) => Read(() => File.GetString(key)) ?? "";

    private static double? Length(string key) => Read(() => File.GetDouble(key));

    private static List<string> List(string key) => Read(() => File.GetList(key))?.ToList() ?? [];

    private static T Choice<T>(string key) where T : struct, Enum => Enum.TryParse<T>(Text(key), out var choice) ? choice : default;

    private static T? Read<T>(Func<T?> read)
    {
        try { return read(); }
        catch (Exception ex) { LogFailure(ex); return default; }
    }

    // A value the core refuses, or a failed write, is logged and the old value stays.
    private static void Try(Action change)
    {
        try { change(); }
        catch (Exception ex) { LogFailure(ex); }
    }

    private static void Write(string key, bool value) => Store(key, () => File.Set(key, value));

    private static void Write(string key, int value) => Store(key, () => File.Set(key, value));

    private static void Write(string key, double value) => Store(key, () => File.Set(key, value));

    private static void Write(string key, string value) => Store(key, () => File.Set(key, value));

    private static void Write(string key, IEnumerable<string> value) => Store(key, () => File.Set(key, value));

    private static void Store(string key, Action change)
    {
        Try(change);
        Instance.Changed?.Invoke(key);
        Instance.Tell(key);
    }

    private void Tell(string key)
    {
        switch (key)
        {
            case SettingKey.PlayerNoticeAtBottom: NoticePositionChanged?.Invoke(NoticeAtBottom); break;
            case SettingKey.PlayerSidebarLayout: SidebarLayoutChanged?.Invoke(); break;
            case SettingKey.InternetArtistArt: NotifyInternetArtistArtChanged(); break;
            case SettingKey.HubWindowGlazeOpacity: WindowGlazeChanged?.Invoke(); break;
            case SettingKey.HubMaterial: HubMaterialChanged?.Invoke(HubMaterial); break;
            case SettingKey.HubAcrylicOpacity: AcrylicOpacityChanged?.Invoke(AcrylicOpacity); break;
            case SettingKey.PlayerAccentColour: AccentColourChanged?.Invoke(AccentColour); break;
            case SettingKey.PlayerAdaptiveAppTheme: AdaptiveAppThemeChanged?.Invoke(AdaptiveAppTheme); break;
            case SettingKey.AppTheme: AppThemeChanged?.Invoke(Theme); break;
        }
    }

    private static void LogFailure(Exception ex) => AppLog.Append(LogFile, ex.ToString());

    private static RiseSettings OpenFile()
    {
        try
        {
            var settings = RiseSettings.Open(Path.Combine(AppFolders.Here.State, "settings.json"), out var opened);
            if (opened == SettingsOpened.Recovered)
                AppLog.Append(LogFile, "The settings file was damaged; it was set aside and defaults are in use.");
            if (opened == SettingsOpened.New) Import(settings);
            return settings;
        }
        catch (Exception ex)
        {
            // Settings must never stop the app starting: fall back to a file that only lasts this session.
            LogFailure(ex);
            return RiseSettings.Open(Path.Combine(Path.GetTempPath(), $"rise-settings-{Environment.ProcessId}.json"), out _);
        }
    }

    // Earlier builds kept every setting in LocalSettings. They are copied once; LocalSettings is left as it was.
    private static void Import(RiseSettings settings) => Try(() =>
    {
        var count = settings.Import(ApplicationData.Current.LocalSettings.Values);
        AppLog.Append(LogFile, $"Imported {count} settings from LocalSettings.");
    });
}
