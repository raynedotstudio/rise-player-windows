using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.Storage;

namespace Rise.App.Player;

// Persisted player preferences, kept in the core's settings file. Every read falls back to a default and every write is best-effort,
// so a damaged or unavailable settings store never stops the app from starting.
internal static class PlayerSettings
{
    private const string SettingsLogFile = "settings.log";
    private const string KeyVisualisation = "Player.Visualisation";
    private const string KeyVisualiserMode = "Player.VisualiserMode";
    private const string KeyAppTheme = "App.Theme";
    private const string KeyLanguage = "App.Language";
    private const string KeyVolume = "Player.Volume";
    private const string KeyVisualiserColourSource = "Player.VisualiserColourSource";
    private const string KeyCustomVisualiserColours = "Player.CustomVisualiserColours";
    private const string KeySidebarWidth = "Player.SidebarWidth";
    private const string KeySidebarLayout = "Player.SidebarLayout";
    private const string KeyLibraryFolders = "Player.Library.Folders";
    private const string KeyContentHubSidebarWidth = "Player.ContentHubSidebarWidth";
    private const string KeyEmbedExternalSubtitles = "Player.Subtitles.EmbedExternal";
    private const string KeyCrossfadeEnabled = "Player.Crossfade.Enabled";
    private const string KeyAdaptiveAppTheme = "Player.AdaptiveAppTheme";
    private const string KeyAccentColour = "Player.AccentColour";
    private const string KeyCrossfadeSeconds = "Player.Crossfade.Seconds";
    private const string KeySeekBackSeconds = "Player.Seek.BackSeconds";
    private const string KeySeekForwardSeconds = "Player.Seek.ForwardSeconds";
    private const string KeyWindowWidth = "Window.Width";
    private const string KeyWindowHeight = "Window.Height";
    private const string KeyHasSeenWelcome = "Player.HasSeenWelcome";
    private const string KeyLyricsInternetFallback = "Lyrics.InternetFallback";
    private const string KeyLyricsLrclib = "Lyrics.Lrclib";
    private const string KeyLyricsUnison = "Lyrics.Unison";
    private const string KeyLyricsEmbed = "Lyrics.EmbedFound";
    private const string KeyAmmShowContextMenu = "Amm.ShowContextMenu";
    private const string KeyAmmShowProperties = "Amm.ShowProperties";
    private const string KeyAmmShowConvert = "Amm.ShowConvert";
    private const string KeyTransportLayout = "Player.TransportLayout";
    private const string KeyNoticeAtBottom = "Player.NoticeAtBottom";
    private const string KeyStartInContentHub = "Player.StartInContentHub";
    private const string KeyNoticeTimeout = "Player.NoticeTimeoutSeconds";
    internal const int DefaultNoticeTimeoutSeconds = 5;
    internal const int MaxNoticeTimeoutSeconds = 60;
    private const string KeyTransportPreset = "Player.TransportPreset";
    private const string KeyTimeOnSeekBar = "Player.TimeOnSeekBar";
    private const string KeyShuffleRepeatInQueue = "Player.ShuffleRepeatInQueue";
    private const string KeyAudioDevice = "Player.AudioDevice";
    private const string KeyStreamingEnabled = "Player.Stream.Enabled";
    private const string KeyStreamQuality = "Player.Stream.Quality";
    private const string KeyBrowserCookies = "Player.Stream.BrowserCookies";
    private const string KeyQueueTabs = "Player.QueueTabs";
    private const string KeySmartQueue = "Player.Stream.SmartQueue";
    private const string KeyFusedLibrary = "Player.Stream.FusedLibrary";
    private const string KeyLibrarySourceFilter = "Library.SourceFilter";
    private const string KeyAutoResume = "Player.Resume.Auto";
    private const string KeyPreferredAudioLanguages = "Player.Tracks.PreferredAudio";
    private const string KeyPreferredSubtitleLanguages = "Player.Tracks.PreferredSubtitles";
    private const string KeyShowRecentMedia = "Privacy.ShowRecentMedia";
    private const string KeyPlaybackPositionHistory = "Privacy.PlaybackPositionHistory";
    private const string KeyInternetArtistArt = "Internet.ArtistArt";
    private const string KeyCacheArtistArt = "Library.Cache.ArtistArt";
    private const string KeyCacheAlbumArt = "Library.Cache.AlbumArt";
    private const string KeyCacheVideoThumbnails = "Library.Cache.VideoThumbnails";
    private const string KeyAnimatedArt = "Library.AnimatedArt";
    private const string KeyArtistInfo = "Internet.ArtistInfo";
    private const string KeyAlbumInfo = "Internet.AlbumInfo";
    private const string KeySimilarArtists = "Internet.SimilarArtists";
    private const string KeyControlsShowWhenPaused = "Player.Controls.ShowWhenPaused";
    private const string KeyControlsDismissSeconds = "Player.Controls.DismissSeconds";
    internal const int DefaultControlsDismissSeconds = 3;
    private const string KeyVolumeBoostPercent = "Player.Volume.BoostPercent";
    internal const int MaxVolumeBoostPercent = 100;
    private const string KeyAutoResize = "Player.Video.AutoResize";
    private const string KeyCdRipFormat = "Cd.Rip.Format";
    private const string KeyCdRipBitrate = "Cd.Rip.Bitrate";
    private const string KeyWindowGlazeEnabled = "Hub.WindowGlaze.Enabled";
    private const string KeyWindowGlazeOpacity = "Hub.WindowGlaze.Opacity";
    private const string KeyHubMaterial = "Hub.Material";
    private const string KeyAcrylicOpacity = "Hub.Acrylic.Opacity";
    internal const int DefaultAcrylicOpacity = 80;
    internal const int DefaultWindowGlazeOpacity = 75;
    internal const int MaxWindowGlazeOpacity = 75;
    internal const string DefaultHubMaterial = "Mica";
    internal static readonly string[] SupportedHubMaterials = { "Tabbed", "Mica", "Acrylic" };

    private const string DefaultLanguage = "en-GB";
    private const string DefaultColourSource = "AlbumArt";
    internal const string DefaultCustomColour = "#FF3B30";
    private const int DefaultCrossfadeSeconds = 3;
    internal const int DefaultSeekBackSeconds = 10;
    internal const int DefaultSeekForwardSeconds = 30;
    internal static readonly int[] SupportedSeekSeconds = [5, 10, 15, 20, 30];
    private const int MinWindowWidth = 360;
    private const int MinWindowHeight = 300;

    internal const int MinCrossfadeSeconds = 1;
    internal const int MaxCrossfadeSeconds = 12;

    internal static readonly string[] SupportedLanguages = { "en-GB", "en-US", "es-ES" };

    private const string SettingsFileName = "settings.json";

    // The settings file is owned by the Rust core, which also holds each known key's default and rules.
    // Opened on first use; the first run imports what earlier builds kept in LocalSettings.
    private static readonly Lazy<RiseSettings> store = new(OpenStore, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static RiseSettings Store => store.Value;

    private static RiseSettings OpenStore()
    {
        try
        {
            var settings = RiseSettings.Open(Path.Combine(ApplicationData.Current.LocalFolder.Path, SettingsFileName), out var opened);
            if (opened == SettingsOpened.Recovered)
                AppLog.Append(SettingsLogFile, "The settings file was damaged; it was set aside and defaults are in use.");
            if (opened == SettingsOpened.New) ImportLocalSettings(settings);
            return settings;
        }
        catch (Exception ex)
        {
            // Settings must never stop the app starting: fall back to a file that only lasts this session.
            LogFailure("Could not open the settings file", ex);
            return RiseSettings.Open(Path.Combine(Path.GetTempPath(), $"rise-settings-{Environment.ProcessId}.json"), out _);
        }
    }

    // Earlier builds kept every preference in LocalSettings. They are copied once; LocalSettings is left as it was.
    private static void ImportLocalSettings(RiseSettings settings)
    {
        try
        {
            var count = settings.Import(ApplicationData.Current.LocalSettings.Values);
            AppLog.Append(SettingsLogFile, $"Imported {count} settings from LocalSettings.");
        }
        catch (Exception ex) { LogFailure("Could not import LocalSettings", ex); }
    }

    // Reads a known key: the core supplies its default and applies its rules, so no fallback is needed here.
    private static bool Bool(string key) => Guard(key, () => Store.GetBool(key)) ?? false;

    private static int Int(string key) => Guard(key, () => Store.GetInt(key)) ?? 0;

    private static string Text(string key) => Guard(key, () => Store.GetString(key)) ?? "";

    // Reads a key the core keeps as given; the caller supplies the fallback and any normalising.
    private static T Read<T>(string key, T fallback, Func<T, T>? normalise = null)
    {
        try
        {
            var value = Store.Get(key);
            object? result = value.ValueKind switch
            {
                JsonValueKind.True or JsonValueKind.False when typeof(T) == typeof(bool) => value.GetBoolean(),
                JsonValueKind.Number when typeof(T) == typeof(int) && value.TryGetInt32(out var i) => i,
                JsonValueKind.Number when typeof(T) == typeof(double) => value.GetDouble(),
                JsonValueKind.String when typeof(T) == typeof(string) => value.GetString(),
                _ => null,
            };
            if (result is T typed) return normalise is null ? typed : normalise(typed);
        }
        catch (Exception ex) { LogFailure($"Could not read '{key}'", ex); }
        return fallback;
    }

    private static TValue? Guard<TValue>(string key, Func<TValue?> read) where TValue : struct
    {
        try { return read(); }
        catch (Exception ex) { LogFailure($"Could not read '{key}'", ex); return null; }
    }

    private static string? Guard(string key, Func<string?> read)
    {
        try { return read(); }
        catch (Exception ex) { LogFailure($"Could not read '{key}'", ex); return null; }
    }

    // Best-effort: a value the core refuses, or a failed write, is logged and the old value stays.
    private static void Write(string key, object value)
    {
        try
        {
            switch (value)
            {
                case bool b: Store.Set(key, b); break;
                case int i: Store.Set(key, i); break;
                case double d: Store.Set(key, d); break;
                case string text: Store.Set(key, text); break;
                case IEnumerable<string> list: Store.Set(key, list); break;
                default: throw new ArgumentException($"Settings cannot hold a {value.GetType().Name}.", nameof(value));
            }
        }
        catch (Exception ex) { LogFailure($"Could not save '{key}'", ex); }
    }

    private static void Remove(string key)
    {
        try { Store.Remove(key); }
        catch (Exception ex) { LogFailure($"Could not remove '{key}'", ex); }
    }

    private static void LogFailure(string message, Exception ex) => AppLog.Append(SettingsLogFile, $"{message}: {ex}");

    internal static (AudioVisualisation Visualisation, bool VisualiserMode) Load()
    {
        var vis = AudioVisualisation.Ambience;
        if (Read<string?>(KeyVisualisation, null) is { } visStr
            && Enum.TryParse<AudioVisualisation>(visStr, out var parsed) && Enum.IsDefined(parsed))
        {
            vis = parsed;
        }
        return (vis, Bool(KeyVisualiserMode));
    }

    internal static void Save(AudioVisualisation visualisation, bool visualiserMode)
    {
        Write(KeyVisualisation, visualisation.ToString());
        Write(KeyVisualiserMode, visualiserMode);
    }

    internal static bool LoadNoticeAtBottom() => Bool(KeyNoticeAtBottom);

    // When on, launching the app opens the content hub instead of the player.
    internal static bool LoadStartInContentHub() => Bool(KeyStartInContentHub);

    internal static void SaveStartInContentHub(bool enabled) => Write(KeyStartInContentHub, enabled);

    // Seconds before a notice auto-dismisses; 0 keeps notices until they are closed.
    internal static int LoadNoticeTimeoutSeconds() =>
        Int(KeyNoticeTimeout);

    internal static void SaveNoticeTimeoutSeconds(int seconds) =>
        Write(KeyNoticeTimeout, seconds);

    internal static bool LoadControlsShowWhenPaused() => Bool(KeyControlsShowWhenPaused);

    internal static void SaveControlsShowWhenPaused(bool enabled) => Write(KeyControlsShowWhenPaused, enabled);

    // Seconds the on-screen controls stay up after the last interaction; 0 keeps them until the pointer leaves.
    internal static int LoadControlsDismissSeconds() =>
        Int(KeyControlsDismissSeconds);

    internal static void SaveControlsDismissSeconds(int seconds) =>
        Write(KeyControlsDismissSeconds, seconds);

    internal static event Action<bool>? NoticePositionChanged;

    internal static void SaveNoticeAtBottom(bool atBottom)
    {
        Write(KeyNoticeAtBottom, atBottom);
        NoticePositionChanged?.Invoke(atBottom);
    }

    internal static string? LoadTransportLayout() => Read<string?>(KeyTransportLayout, null);

    internal static void SaveTransportLayout(string layout) => Write(KeyTransportLayout, layout);

    // A stored layout from before presets existed counts as Custom, so existing customisation is kept.
    internal static TransportLayoutPreset LoadTransportPreset()
    {
        if (Read<string?>(KeyTransportPreset, null) is { } name && Enum.TryParse<TransportLayoutPreset>(name, out var preset) && Enum.IsDefined(preset))
            return preset;
        return Read<string?>(KeyTransportLayout, null) is null ? TransportLayoutPreset.Default : TransportLayoutPreset.Custom;
    }

    internal static void SaveTransportPreset(TransportLayoutPreset preset) => Write(KeyTransportPreset, preset.ToString());

    internal static bool LoadTimeOnSeekBar() => Bool(KeyTimeOnSeekBar);

    // mpv device name, such as "wasapi/{guid}". Empty means mpv's default output device.
    internal static string LoadAudioDevice() => Text(KeyAudioDevice);

    internal static void SaveAudioDevice(string device) => Write(KeyAudioDevice, device);

    internal static string LoadCdRipFormat() =>
        Read(KeyCdRipFormat, CdRipper.DefaultFormat, tag => CdRipper.IsSupportedFormat(tag) ? CdRipper.NormaliseFormat(tag) : CdRipper.DefaultFormat);

    internal static void SaveCdRipFormat(string format) => Write(KeyCdRipFormat, CdRipper.NormaliseFormat(format));

    internal static int LoadCdRipBitrate() => Read(KeyCdRipBitrate, CdRipper.DefaultBitrate, CdRipper.NormaliseBitrate);

    internal static void SaveCdRipBitrate(int bitrate) => Write(KeyCdRipBitrate, CdRipper.NormaliseBitrate(bitrate));

    // Master switch for link and online stream playback. Off blocks all streaming features.
    internal static bool LoadStreamingEnabled() => Bool(KeyStreamingEnabled);

    internal static void SaveStreamingEnabled(bool enabled) => Write(KeyStreamingEnabled, enabled);

    // Preset id: "auto", "1080", "720" or "audio". Mapped to a yt-dlp format string by the playback service.
    internal static string LoadStreamQuality() => Text(KeyStreamQuality);

    internal static void SaveStreamQuality(string quality) => Write(KeyStreamQuality, quality);

    // When on, similar songs join the end of the queue as its last song starts.
    internal static IReadOnlyList<QueueTab> LoadQueueTabs() => QueueTabs.Parse(Read<string?>(KeyQueueTabs, null));

    internal static void SaveQueueTabs(IEnumerable<QueueTab> tabs) => Write(KeyQueueTabs, QueueTabs.Format(tabs));

    internal static bool LoadSmartQueue() => Bool(KeySmartQueue);

    internal static void SaveSmartQueue(bool enabled) => Write(KeySmartQueue, enabled);

    // When on, the songs saved in the signed-in streaming service join the library's pages and search.
    internal static bool LoadFusedLibrary() => Bool(KeyFusedLibrary);

    internal static void SaveFusedLibrary(bool enabled) => Write(KeyFusedLibrary, enabled);

    // Which songs the library pages show while the fused library is on: all, this device's, or the streaming service's.
    internal static LibrarySourceFilter LoadLibrarySourceFilter() =>
        Enum.IsDefined((LibrarySourceFilter)Int(KeyLibrarySourceFilter)) ? (LibrarySourceFilter)Int(KeyLibrarySourceFilter) : LibrarySourceFilter.All;

    internal static void SaveLibrarySourceFilter(LibrarySourceFilter filter) => Write(KeyLibrarySourceFilter, (int)filter);

    // When on, yt-dlp reads cookies from the installed Edge browser so signed-in streams work.
    internal static bool LoadBrowserCookies() => Bool(KeyBrowserCookies);

    internal static void SaveBrowserCookies(bool enabled) => Write(KeyBrowserCookies, enabled);

    internal static void SaveTimeOnSeekBar(bool enabled) => Write(KeyTimeOnSeekBar, enabled);

    // On by default. When off, shuffle and repeat move to the now-playing bar as ordinary controls.
    internal static bool LoadShuffleRepeatInQueue() => Bool(KeyShuffleRepeatInQueue);

    internal static void SaveShuffleRepeatInQueue(bool enabled) => Write(KeyShuffleRepeatInQueue, enabled);

    internal static ElementTheme LoadTheme()
    {
        if (Read<string?>(KeyAppTheme, null) is { } str
            && Enum.TryParse<ElementTheme>(str, out var theme) && Enum.IsDefined(theme))
        {
            return theme;
        }
        return ElementTheme.Default;
    }

    // Raised after every save so each open window (shell, content hub, settings) applies the theme to its own root.
    internal static event Action<ElementTheme>? AppThemeChanged;

    internal static bool LoadWindowGlazeEnabled() => Bool(KeyWindowGlazeEnabled);

    internal static event Action? WindowGlazeChanged;

    internal static void SaveWindowGlazeEnabled(bool enabled)
    {
        Write(KeyWindowGlazeEnabled, enabled);
        WindowGlazeChanged?.Invoke();
    }

    // Stored as a whole percentage. Clamped so the glaze never covers the content completely.
    internal static int LoadWindowGlazeOpacity() =>
        Int(KeyWindowGlazeOpacity);

    internal static void SaveWindowGlazeOpacity(int percent)
    {
        Write(KeyWindowGlazeOpacity, percent);
        WindowGlazeChanged?.Invoke();
    }

    internal static string LoadHubMaterial() =>
        Text(KeyHubMaterial);

    internal static event Action<string>? HubMaterialChanged;

    internal static void SaveHubMaterial(string material)
    {
        Write(KeyHubMaterial, material);
        HubMaterialChanged?.Invoke(material);
    }

    internal static int LoadAcrylicOpacity() =>
        Int(KeyAcrylicOpacity);

    internal static event Action<int>? AcrylicOpacityChanged;

    internal static void SaveAcrylicOpacity(int percent)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        Write(KeyAcrylicOpacity, clamped);
        AcrylicOpacityChanged?.Invoke(clamped);
    }

    internal static void SaveTheme(ElementTheme theme)
    {
        Write(KeyAppTheme, theme.ToString());
        AppThemeChanged?.Invoke(theme);
    }

    // When on, artist and album pages switch the whole app theme to match their artwork colour, instead of only recolouring the page.
    internal const string AccentColourAdaptive = "Adaptive";
    internal const string AccentColourAlbumArt = "AlbumArt";
    internal const string AccentColourSystem = "System";

    internal static string LoadAccentColour() => Text(KeyAccentColour);

    internal static event Action<string>? AccentColourChanged;

    internal static void SaveAccentColour(string value)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? AccentColourSystem : value.Trim();
        Write(KeyAccentColour, normalized);
        AccentColourChanged?.Invoke(normalized);
    }

    internal static bool LoadAdaptiveAppTheme() => Bool(KeyAdaptiveAppTheme);

    internal static event Action<bool>? AdaptiveAppThemeChanged;

    internal static void SaveAdaptiveAppTheme(bool enabled)
    {
        Write(KeyAdaptiveAppTheme, enabled);
        AdaptiveAppThemeChanged?.Invoke(enabled);
    }

    // Language tags: "en-GB" (default), "en-US", "es-ES". Empty means follow the system language.
    internal static string LoadLanguage() =>
        Text(KeyLanguage);

    internal static void SaveLanguage(string tag) => Write(KeyLanguage, tag);

    // Subtitle appearance. Colours are #RRGGBB and map to mpv's sub-* properties.
    internal sealed record SubtitleStyle(
        int FontSize,
        string TextColour,
        bool Outline,
        string OutlineColour,
        int OutlineSize,
        int ShadowDepth,
        bool Background,
        string BackgroundColour,
        int BackgroundOpacity,
        int BottomMargin,
        int                Padding = 12,

        int CornerRadius = 6,
        int BlurRadius = 6,
        string FontFamily = "")
    {
        public static SubtitleStyle Default { get; } = new(55, "#FFFFFF", false, "#000000", 3, 2, true, "#000000", 75, 22, 12, 6, 6, "");

        // mpv property writes for this style, as (name, value) pairs.
        public IEnumerable<(string Name, string Value)> ToMpvProperties()
        {
            var opacity = (int)Math.Round(BackgroundOpacity * 255 / 100.0);
            yield return ("sub-font-size", Invariant(FontSize));
            yield return ("sub-color", MpvColour(TextColour, 255));
            yield return ("sub-border-style", Background ? "opaque-box" : "outline-and-shadow");
            yield return ("sub-border-size", Invariant(Outline ? OutlineSize : 0));
            yield return ("sub-border-color", MpvColour(OutlineColour, 255));
            yield return ("sub-shadow-offset", Invariant(ShadowDepth));
            yield return ("sub-back-color", Background ? MpvColour(BackgroundColour, opacity) : MpvColour("#000000", 0));
            yield return ("sub-margin-y", Invariant(BottomMargin));
        }

        // The WinUI overlay renders the subtitles, so mpv's own drawing is switched off.
        public static string MpvVisibility => "no";

        // mpv colours are #AARRGGBB.
        private static string MpvColour(string rgb, int alpha) => $"#{alpha:X2}{rgb.Substring(1)}";

        private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    // Each part has its own default and range in the core, so a damaged value falls back on its own.
    internal static SubtitleStyle LoadSubtitleStyle() => new(
        FontSize: Int("Subtitle.FontSize"),
        TextColour: Text("Subtitle.TextColour"),
        Outline: Bool("Subtitle.Outline"),
        OutlineColour: Text("Subtitle.OutlineColour"),
        OutlineSize: Int("Subtitle.OutlineSize"),
        ShadowDepth: Int("Subtitle.ShadowDepth"),
        Background: Bool("Subtitle.Background"),
        BackgroundColour: Text("Subtitle.BackgroundColour"),
        BackgroundOpacity: Int("Subtitle.BackgroundOpacity"),
        BottomMargin: Int("Subtitle.BottomMargin"),
        Padding: Int("Subtitle.Padding"),
        CornerRadius: Int("Subtitle.CornerRadius"),
        BlurRadius: Int("Subtitle.BlurRadius"),
        FontFamily: Text("Subtitle.FontFamily"));

    internal static void SaveSubtitleStyle(SubtitleStyle style)
    {
        Write("Subtitle.FontSize", style.FontSize);
        Write("Subtitle.TextColour", style.TextColour);
        Write("Subtitle.Outline", style.Outline);
        Write("Subtitle.OutlineColour", style.OutlineColour);
        Write("Subtitle.OutlineSize", style.OutlineSize);
        Write("Subtitle.ShadowDepth", style.ShadowDepth);
        Write("Subtitle.Background", style.Background);
        Write("Subtitle.BackgroundColour", style.BackgroundColour);
        Write("Subtitle.BackgroundOpacity", style.BackgroundOpacity);
        Write("Subtitle.BottomMargin", style.BottomMargin);
        Write("Subtitle.Padding", style.Padding);
        Write("Subtitle.CornerRadius", style.CornerRadius);
        Write("Subtitle.BlurRadius", style.BlurRadius);
        Write("Subtitle.FontFamily", style.FontFamily);
    }

    // Comma-separated language codes in preference order, for mpv's alang and slang. Empty means no preference.
    internal static (string AudioLanguages, string SubtitleLanguages) LoadPreferredTrackLanguages()
    {
        var defaults = DefaultPreferredTrackLanguages();
        // The core drops unsafe codes; with nothing stored the system region decides.
        return (Read<string?>(KeyPreferredAudioLanguages, null) ?? defaults,
                Read<string?>(KeyPreferredSubtitleLanguages, null) ?? defaults);
    }

    // Ordered so the system region's English variant comes first; other regions fall back to en-GB.
    private static string DefaultPreferredTrackLanguages() =>
        RegionInfo.CurrentRegion.TwoLetterISORegionName switch
        {
            "US" => "en-US,en-CA,en-GB,en,ja",
            "CA" => "en-CA,en-GB,en-US,en,ja",
            _ => "en-GB,en-CA,en-US,en,ja"
        };

    internal static void SavePreferredTrackLanguages(string audioLanguages, string subtitleLanguages)
    {
        Write(KeyPreferredAudioLanguages, audioLanguages);
        Write(KeyPreferredSubtitleLanguages, subtitleLanguages);
    }

    internal static bool LoadAutoResume() => Bool(KeyAutoResume);

    internal static void SaveAutoResume(bool enabled) => Write(KeyAutoResume, enabled);

    internal static bool LoadShowRecentMedia() => Bool(KeyShowRecentMedia);

    internal static void SaveShowRecentMedia(bool enabled) => Write(KeyShowRecentMedia, enabled);

    internal static bool LoadPlaybackPositionHistory() => Bool(KeyPlaybackPositionHistory);

    internal static void SavePlaybackPositionHistory(bool enabled) => Write(KeyPlaybackPositionHistory, enabled);

    internal static bool LoadInternetArtistArt() => Bool(KeyInternetArtistArt);

    internal static event Action? InternetArtistArtChanged;

    internal static void NotifyInternetArtistArtChanged() => InternetArtistArtChanged?.Invoke();

    internal static void SaveInternetArtistArt(bool enabled)
    {
        Write(KeyInternetArtistArt, enabled);
        InternetArtistArtChanged?.Invoke();
    }

    // Caching writes art to disk so it isn't fetched again. Turning it off only stops new files being written.
    internal static bool LoadCacheArtistArt() => Bool(KeyCacheArtistArt);

    internal static void SaveCacheArtistArt(bool enabled) => Write(KeyCacheArtistArt, enabled);

    internal static bool LoadCacheAlbumArt() => Bool(KeyCacheAlbumArt);

    internal static void SaveCacheAlbumArt(bool enabled) => Write(KeyCacheAlbumArt, enabled);

    internal static bool LoadCacheVideoThumbnails() => Bool(KeyCacheVideoThumbnails);

    internal static void SaveCacheVideoThumbnails(bool enabled) => Write(KeyCacheVideoThumbnails, enabled);

    // Each of these needs the master internet switch on as well. They are checked by the artist page.
    internal static bool LoadArtistInfo() => LoadInternetArtistArt() && Bool(KeyArtistInfo);

    internal static void SaveArtistInfo(bool enabled) => Write(KeyArtistInfo, enabled);

    internal static bool LoadAlbumInfo() => LoadInternetArtistArt() && Bool(KeyAlbumInfo);

    internal static void SaveAlbumInfo(bool enabled) => Write(KeyAlbumInfo, enabled);

    internal static bool LoadSimilarArtists() => LoadInternetArtistArt() && Bool(KeySimilarArtists);

    internal static void SaveSimilarArtists(bool enabled) => Write(KeySimilarArtists, enabled);

    // Animated album and artist art from Apple Music. Only applies when internet artist art is on.
    internal static bool LoadAnimatedArt() => Bool(KeyAnimatedArt);

    internal static void SaveAnimatedArt(bool enabled) => Write(KeyAnimatedArt, enabled);


    // Resume positions live in the settings file, with their rules (see RiseSettings.Resume*).
    internal static long? LoadResumePosition(string path)
    {
        try { return Store.ResumeGet(path); }
        catch (Exception ex) { LogFailure("Could not read a resume position", ex); return null; }
    }

    internal static void UpdateResumePosition(string path, long positionMs, long durationMs)
    {
        try { Store.ResumeUpdate(path, positionMs, durationMs); }
        catch (Exception ex) { LogFailure("Could not save a resume position", ex); }
    }

    internal static void ClearResumePositions(string? path = null)
    {
        try { Store.ResumeClear(path); }
        catch (Exception ex) { LogFailure("Could not clear resume positions", ex); }
    }

    internal static int LoadVolume() => Int(KeyVolume);

    internal static void SaveVolume(int volume) => Write(KeyVolume, volume);

    // Extra gain above 100%, in steps of 25 (0 = off, 100 = up to 200% of the original volume).
    internal static int LoadVolumeBoostPercent() =>
        Int(KeyVolumeBoostPercent);

    internal static void SaveVolumeBoostPercent(int percent) =>
        Write(KeyVolumeBoostPercent, percent);

    // Values: "never", "always", "launch".
    internal static string LoadAutoResize() =>
        Text(KeyAutoResize);

    internal static void SaveAutoResize(string mode) => Write(KeyAutoResize, mode);

    internal static (bool ShowMenu, bool ShowProperties, bool ShowConvert) LoadAmmContextMenu() =>
        (Bool(KeyAmmShowContextMenu), Bool(KeyAmmShowProperties), Bool(KeyAmmShowConvert));

    internal static void SaveAmmContextMenu(bool showMenu, bool showProperties, bool showConvert)
    {
        Write(KeyAmmShowContextMenu, showMenu);
        Write(KeyAmmShowProperties, showProperties);
        Write(KeyAmmShowConvert, showConvert);
    }

    // Colours are on for every source except the built-in visualiser palette.
    internal static bool LoadUseAlbumArtVisualiserColors() => LoadVisualiserColourSource() != "BuiltIn";

    internal static void SaveUseAlbumArtVisualiserColors(bool value) =>
        SaveVisualiserColourSource(value ? "AlbumArt" : "BuiltIn");

    // Values: "AlbumArt", "SystemAccent", "BuiltIn", "Custom".
    internal static string LoadVisualiserColourSource() => Text(KeyVisualiserColourSource);

    internal static void SaveVisualiserColourSource(string value) => Write(KeyVisualiserColourSource, value);

    // Between 1 and 8 #RRGGBB values; the core caps the list and supplies the default colour when it is empty.
    internal static List<string> LoadCustomVisualiserColours() => Store.GetList(KeyCustomVisualiserColours).ToList();

    internal static void SaveCustomVisualiserColours(IEnumerable<string> colours) => Write(KeyCustomVisualiserColours, colours.ToArray());

    internal static double LoadSidebarWidth(double fallback) => Read(KeySidebarWidth, fallback);

    internal static void SaveSidebarWidth(double width) => Write(KeySidebarWidth, width);

    internal static double LoadContentHubSidebarWidth(double fallback) => Read(KeyContentHubSidebarWidth, fallback);

    internal static void SaveContentHubSidebarWidth(double width) => Write(KeyContentHubSidebarWidth, width);

    internal static List<SidebarSection> LoadSidebarLayout() =>
        SidebarLayout.Normalise(SidebarLayout.Deserialise(Read<string?>(KeySidebarLayout, null)));

    // Raised after every save so open views (the content hub, settings pages) can refresh.
    internal static event Action? SidebarLayoutChanged;

    internal static void SaveSidebarLayout(List<SidebarSection> sections)
    {
        Write(KeySidebarLayout, SidebarLayout.Serialise(sections));
        SidebarLayoutChanged?.Invoke();
    }

    // The library folder list. Older builds' separate music and video lists were merged into it on import.
    // Until the user first saves the list, the system Music and Videos folders are used.
    internal static List<string> LoadLibraryFolders()
    {
        if (Store.Get(KeyLibraryFolders).ValueKind == JsonValueKind.Array)
            return Store.GetList(KeyLibraryFolders).ToList();
        var seeded = new List<string>();
        AddIfPresent(seeded, Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        AddIfPresent(seeded, Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        return seeded;
    }

    internal static void SaveLibraryFolders(List<string> folders) => Write(KeyLibraryFolders, folders);

    private static void AddIfPresent(List<string> folders, string path)
    {
        if (!string.IsNullOrWhiteSpace(path)) folders.Add(path);
    }

    internal static bool LoadLyricsInternetFallback() => Bool(KeyLyricsInternetFallback);

    internal static void SaveLyricsInternetFallback(bool value) => Write(KeyLyricsInternetFallback, value);

    internal static bool LoadLyricsLrclib() => Bool(KeyLyricsLrclib);

    internal static void SaveLyricsLrclib(bool value) => Write(KeyLyricsLrclib, value);

    internal static bool LoadLyricsUnison() => Bool(KeyLyricsUnison);

    internal static void SaveLyricsUnison(bool value) => Write(KeyLyricsUnison, value);

    internal static bool LoadLyricsEmbed() => Bool(KeyLyricsEmbed);

    internal static void SaveLyricsEmbed(bool value) => Write(KeyLyricsEmbed, value);

    internal static bool LoadEmbedExternalSubtitles() => Bool(KeyEmbedExternalSubtitles);

    internal static void SaveEmbedExternalSubtitles(bool value) => Write(KeyEmbedExternalSubtitles, value);

    internal static bool LoadCrossfadeEnabled() => Bool(KeyCrossfadeEnabled);

    internal static void SaveCrossfadeEnabled(bool value) => Write(KeyCrossfadeEnabled, value);

    internal static int LoadCrossfadeSeconds() =>
        Int(KeyCrossfadeSeconds);

    internal static void SaveCrossfadeSeconds(int seconds) =>
        Write(KeyCrossfadeSeconds, seconds);

    internal static int NormalizeSeekSeconds(int seconds, int fallback) =>
        Array.IndexOf(SupportedSeekSeconds, seconds) >= 0 ? seconds : fallback;

    internal static int LoadSeekBackSeconds() =>
        Int(KeySeekBackSeconds);

    internal static void SaveSeekBackSeconds(int seconds) =>
        Write(KeySeekBackSeconds, NormalizeSeekSeconds(seconds, DefaultSeekBackSeconds));

    internal static int LoadSeekForwardSeconds() =>
        Int(KeySeekForwardSeconds);

    internal static void SaveSeekForwardSeconds(int seconds) =>
        Write(KeySeekForwardSeconds, NormalizeSeekSeconds(seconds, DefaultSeekForwardSeconds));

    internal static (int Width, int Height)? LoadWindowSize()
    {
        var width = Read(KeyWindowWidth, 0);
        var height = Read(KeyWindowHeight, 0);
        return width >= MinWindowWidth && height >= MinWindowHeight ? (width, height) : null;
    }

    internal static void SaveWindowSize(int width, int height)
    {
        Write(KeyWindowWidth, width);
        Write(KeyWindowHeight, height);
    }

    internal static bool LoadHasSeenWelcome() => Bool(KeyHasSeenWelcome);

    internal static void SaveHasSeenWelcome() => Write(KeyHasSeenWelcome, true);

    internal static bool IsComponentEnabled(string key) => Read($"Component.{key}.Enabled", true);
}