using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Rise.App.Player.Services;
using Windows.Foundation.Collections;
using Windows.Storage;

namespace Rise.App.Player;

// Persisted player preferences. Every read falls back to a default and every write is best-effort,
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
    // Legacy keys from the split music and video lists. Read for migration only.
    private const string KeyMusicLibraryFolders = "Player.Library.MusicFolders";
    private const string KeyVideoLibraryFolders = "Player.Library.VideoFolders";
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
    private const string KeyAutoResume = "Player.Resume.Auto";
    private const string KeyPreferredAudioLanguages = "Player.Tracks.PreferredAudio";
    private const string KeyPreferredSubtitleLanguages = "Player.Tracks.PreferredSubtitles";
    private const string KeyResumePositions = "Player.Resume.Positions";
    private const int MaxResumePositions = 200;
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

    private static IPropertySet Values => ApplicationData.Current.LocalSettings.Values;

    // Returns the stored value when it has type T and passes the optional normaliser, otherwise the fallback.
    private static T Read<T>(string key, T fallback, Func<T, T>? normalise = null)
    {
        try
        {
            if (Values.TryGetValue(key, out var raw) && raw is T value)
                return normalise is null ? value : normalise(value);
        }
        catch (Exception ex) { LogFailure($"Could not read '{key}'", ex); }
        return fallback;
    }

    private static void Write(string key, object value)
    {
        try { Values[key] = value; }
        catch (Exception ex) { LogFailure($"Could not save '{key}'", ex); }
    }

    private static void LogFailure(string message, Exception ex) => AppLog.Append(SettingsLogFile, $"{message}: {ex}");

    // A flag that is on unless explicitly stored as false.
    private static bool ReadFlagDefaultOn(string key) => ReadFlagDefaultOn(Values, key);

    private static bool ReadFlagDefaultOn(IPropertySet v, string key) =>
        !v.TryGetValue(key, out var o) || o is not bool b || b;

    internal static (AudioVisualisation Visualisation, bool VisualiserMode) Load()
    {
        var vis = AudioVisualisation.Ambience;
        if (Read<string?>(KeyVisualisation, null) is { } visStr
            && Enum.TryParse<AudioVisualisation>(visStr, out var parsed) && Enum.IsDefined(parsed))
        {
            vis = parsed;
        }
        return (vis, Read(KeyVisualiserMode, false));
    }

    internal static void Save(AudioVisualisation visualisation, bool visualiserMode)
    {
        Write(KeyVisualisation, visualisation.ToString());
        Write(KeyVisualiserMode, visualiserMode);
    }

    internal static bool LoadNoticeAtBottom() => Read(KeyNoticeAtBottom, false);

    // When on, launching the app opens the content hub instead of the player.
    internal static bool LoadStartInContentHub() => Read(KeyStartInContentHub, true);

    internal static void SaveStartInContentHub(bool enabled) => Write(KeyStartInContentHub, enabled);

    // Seconds before a notice auto-dismisses; 0 keeps notices until they are closed.
    internal static int LoadNoticeTimeoutSeconds() =>
        Read(KeyNoticeTimeout, DefaultNoticeTimeoutSeconds, s => Math.Clamp(s, 0, MaxNoticeTimeoutSeconds));

    internal static void SaveNoticeTimeoutSeconds(int seconds) =>
        Write(KeyNoticeTimeout, Math.Clamp(seconds, 0, MaxNoticeTimeoutSeconds));

    internal static bool LoadControlsShowWhenPaused() => ReadFlagDefaultOn(KeyControlsShowWhenPaused);

    internal static void SaveControlsShowWhenPaused(bool enabled) => Write(KeyControlsShowWhenPaused, enabled);

    // Seconds the on-screen controls stay up after the last interaction; 0 keeps them until the pointer leaves.
    internal static int LoadControlsDismissSeconds() =>
        Read(KeyControlsDismissSeconds, DefaultControlsDismissSeconds, s => Math.Clamp(s, 0, 60));

    internal static void SaveControlsDismissSeconds(int seconds) =>
        Write(KeyControlsDismissSeconds, Math.Clamp(seconds, 0, 60));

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

    internal static bool LoadTimeOnSeekBar() => Read(KeyTimeOnSeekBar, false);

    // mpv device name, such as "wasapi/{guid}". Empty means mpv's default output device.
    internal static string LoadAudioDevice() => Read(KeyAudioDevice, "");

    internal static void SaveAudioDevice(string device) => Write(KeyAudioDevice, device);

    internal static string LoadCdRipFormat() =>
        Read(KeyCdRipFormat, CdRipper.DefaultFormat, tag => CdRipper.IsSupportedFormat(tag) ? CdRipper.NormaliseFormat(tag) : CdRipper.DefaultFormat);

    internal static void SaveCdRipFormat(string format) => Write(KeyCdRipFormat, CdRipper.NormaliseFormat(format));

    internal static int LoadCdRipBitrate() => Read(KeyCdRipBitrate, CdRipper.DefaultBitrate, CdRipper.NormaliseBitrate);

    internal static void SaveCdRipBitrate(int bitrate) => Write(KeyCdRipBitrate, CdRipper.NormaliseBitrate(bitrate));

    // Master switch for link and online stream playback. Off blocks all streaming features.
    internal static bool LoadStreamingEnabled() => ReadFlagDefaultOn(KeyStreamingEnabled);

    internal static void SaveStreamingEnabled(bool enabled) => Write(KeyStreamingEnabled, enabled);

    // Preset id: "auto", "1080", "720" or "audio". Mapped to a yt-dlp format string by the playback service.
    internal static string LoadStreamQuality() => Read(KeyStreamQuality, "auto");

    internal static void SaveStreamQuality(string quality) => Write(KeyStreamQuality, quality);

    // When on, yt-dlp reads cookies from the installed Edge browser so signed-in streams work.
    internal static bool LoadBrowserCookies() => Read(KeyBrowserCookies, false);

    internal static void SaveBrowserCookies(bool enabled) => Write(KeyBrowserCookies, enabled);

    internal static void SaveTimeOnSeekBar(bool enabled) => Write(KeyTimeOnSeekBar, enabled);

    // On by default. When off, shuffle and repeat move to the now-playing bar as ordinary controls.
    internal static bool LoadShuffleRepeatInQueue() => Read(KeyShuffleRepeatInQueue, true);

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

    internal static bool LoadWindowGlazeEnabled() => ReadFlagDefaultOn(KeyWindowGlazeEnabled);

    internal static event Action? WindowGlazeChanged;

    internal static void SaveWindowGlazeEnabled(bool enabled)
    {
        Write(KeyWindowGlazeEnabled, enabled);
        WindowGlazeChanged?.Invoke();
    }

    // Stored as a whole percentage. Clamped so the glaze never covers the content completely.
    internal static int LoadWindowGlazeOpacity() =>
        Read(KeyWindowGlazeOpacity, DefaultWindowGlazeOpacity, v => Math.Clamp(v, 0, MaxWindowGlazeOpacity));

    internal static void SaveWindowGlazeOpacity(int percent)
    {
        Write(KeyWindowGlazeOpacity, Math.Clamp(percent, 0, MaxWindowGlazeOpacity));
        WindowGlazeChanged?.Invoke();
    }

    internal static string LoadHubMaterial() =>
        Read<string?>(KeyHubMaterial, null) is { } material && Array.IndexOf(SupportedHubMaterials, material) >= 0
            ? material
            : DefaultHubMaterial;

    internal static event Action<string>? HubMaterialChanged;

    internal static void SaveHubMaterial(string material)
    {
        Write(KeyHubMaterial, material);
        HubMaterialChanged?.Invoke(material);
    }

    internal static int LoadAcrylicOpacity() =>
        Read(KeyAcrylicOpacity, DefaultAcrylicOpacity, v => Math.Clamp(v, 0, 100));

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

    internal static string LoadAccentColour() => Read(KeyAccentColour, AccentColourAdaptive);

    internal static event Action<string>? AccentColourChanged;

    internal static void SaveAccentColour(string value)
    {
        var normalized = string.IsNullOrWhiteSpace(value) ? AccentColourSystem : value.Trim();
        Write(KeyAccentColour, normalized);
        AccentColourChanged?.Invoke(normalized);
    }

    internal static bool LoadAdaptiveAppTheme() => Read(KeyAdaptiveAppTheme, false);

    internal static event Action<bool>? AdaptiveAppThemeChanged;

    internal static void SaveAdaptiveAppTheme(bool enabled)
    {
        Write(KeyAdaptiveAppTheme, enabled);
        AdaptiveAppThemeChanged?.Invoke(enabled);
    }

    // Language tags: "en-GB" (default), "en-US", "es-ES". Empty means follow the system language.
    internal static string LoadLanguage() =>
        Read<string?>(KeyLanguage, null, s => s is not null && SupportedLanguages.Contains(s) ? s : null) ?? DefaultLanguage;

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

    internal static SubtitleStyle LoadSubtitleStyle()
    {
        var d = SubtitleStyle.Default;
        try
        {
            var v = Values;
            return new SubtitleStyle(
                FontSize: ReadInt(v, "Subtitle.FontSize", d.FontSize, 20, 120),
                TextColour: ReadColour(v, "Subtitle.TextColour", d.TextColour),
                Outline: ReadFlagDefaultOn(v, "Subtitle.Outline"),
                OutlineColour: ReadColour(v, "Subtitle.OutlineColour", d.OutlineColour),
                OutlineSize: ReadInt(v, "Subtitle.OutlineSize", d.OutlineSize, 0, 10),
                ShadowDepth: ReadInt(v, "Subtitle.ShadowDepth", d.ShadowDepth, 0, 10),
                Background: !v.TryGetValue("Subtitle.Background", out var bg) || (bg is bool bgb && bgb),
                BackgroundColour: ReadColour(v, "Subtitle.BackgroundColour", d.BackgroundColour),
                BackgroundOpacity: ReadInt(v, "Subtitle.BackgroundOpacity", d.BackgroundOpacity, 0, 100),
                BottomMargin: ReadInt(v, "Subtitle.BottomMargin", d.BottomMargin, 0, 60),
                Padding: ReadInt(v, "Subtitle.Padding", d.Padding, 0, 40),
                CornerRadius: ReadInt(v, "Subtitle.CornerRadius", d.CornerRadius, 0, 40),
                BlurRadius: ReadInt(v, "Subtitle.BlurRadius", d.BlurRadius, 0, 30),
                FontFamily: v.TryGetValue("Subtitle.FontFamily", out var ff) && ff is string ffs ? ffs : d.FontFamily);
        }
        catch (Exception ex) { LogFailure("Could not read subtitle style", ex); return d; }
    }

    internal static void SaveSubtitleStyle(SubtitleStyle style)
    {
        try
        {
            var v = Values;
            v["Subtitle.FontSize"] = style.FontSize;
            v["Subtitle.TextColour"] = style.TextColour;
            v["Subtitle.Outline"] = style.Outline;
            v["Subtitle.OutlineColour"] = style.OutlineColour;
            v["Subtitle.OutlineSize"] = style.OutlineSize;
            v["Subtitle.ShadowDepth"] = style.ShadowDepth;
            v["Subtitle.Background"] = style.Background;
            v["Subtitle.BackgroundColour"] = style.BackgroundColour;
            v["Subtitle.BackgroundOpacity"] = style.BackgroundOpacity;
            v["Subtitle.BottomMargin"] = style.BottomMargin;
            v["Subtitle.Padding"] = style.Padding;
            v["Subtitle.CornerRadius"] = style.CornerRadius;
            v["Subtitle.BlurRadius"] = style.BlurRadius;
            v["Subtitle.FontFamily"] = style.FontFamily;
        }
        catch (Exception ex) { LogFailure("Could not save subtitle style", ex); }
    }

    private static int ReadInt(IPropertySet v, string key, int fallback, int min, int max) =>
        v.TryGetValue(key, out var o) && o is int i ? Math.Clamp(i, min, max) : fallback;

    private static string ReadColour(IPropertySet v, string key, string fallback) =>
        v.TryGetValue(key, out var o) && o is string s && s.Length == 7 && s[0] == '#' ? s : fallback;

    // Comma-separated language codes in preference order, for mpv's alang and slang. Empty means no preference.
    internal static (string AudioLanguages, string SubtitleLanguages) LoadPreferredTrackLanguages()
    {
        var defaults = DefaultPreferredTrackLanguages();
        var audio = Read<string?>(KeyPreferredAudioLanguages, null, s => s) ?? defaults;
        var subs = Read<string?>(KeyPreferredSubtitleLanguages, null, s => s) ?? defaults;
        return (NormaliseLanguageList(audio), NormaliseLanguageList(subs));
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
        Write(KeyPreferredAudioLanguages, NormaliseLanguageList(audioLanguages));
        Write(KeyPreferredSubtitleLanguages, NormaliseLanguageList(subtitleLanguages));
    }

    // Keeps only letters, digits, and hyphens in each code, so a bad entry cannot inject extra mpv syntax.
    private static string NormaliseLanguageList(string raw)
    {
        var codes = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(c => c.All(ch => char.IsLetterOrDigit(ch) || ch == '-'))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return string.Join(",", codes);
    }

    internal static bool LoadAutoResume() => Read(KeyAutoResume, false);

    internal static void SaveAutoResume(bool enabled) => Write(KeyAutoResume, enabled);

    internal static bool LoadShowRecentMedia() => ReadFlagDefaultOn(KeyShowRecentMedia);

    internal static void SaveShowRecentMedia(bool enabled) => Write(KeyShowRecentMedia, enabled);

    internal static bool LoadPlaybackPositionHistory() => ReadFlagDefaultOn(KeyPlaybackPositionHistory);

    internal static void SavePlaybackPositionHistory(bool enabled) => Write(KeyPlaybackPositionHistory, enabled);

    internal static bool LoadInternetArtistArt() => Read(KeyInternetArtistArt, true);

    internal static event Action? InternetArtistArtChanged;

    internal static void NotifyInternetArtistArtChanged() => InternetArtistArtChanged?.Invoke();

    internal static void SaveInternetArtistArt(bool enabled)
    {
        Write(KeyInternetArtistArt, enabled);
        InternetArtistArtChanged?.Invoke();
    }

    // Caching writes art to disk so it isn't fetched again. Turning it off only stops new files being written.
    internal static bool LoadCacheArtistArt() => ReadFlagDefaultOn(KeyCacheArtistArt);

    internal static void SaveCacheArtistArt(bool enabled) => Write(KeyCacheArtistArt, enabled);

    internal static bool LoadCacheAlbumArt() => ReadFlagDefaultOn(KeyCacheAlbumArt);

    internal static void SaveCacheAlbumArt(bool enabled) => Write(KeyCacheAlbumArt, enabled);

    internal static bool LoadCacheVideoThumbnails() => ReadFlagDefaultOn(KeyCacheVideoThumbnails);

    internal static void SaveCacheVideoThumbnails(bool enabled) => Write(KeyCacheVideoThumbnails, enabled);

    // Each of these needs the master internet switch on as well. They are checked by the artist page.
    internal static bool LoadArtistInfo() => LoadInternetArtistArt() && Read(KeyArtistInfo, true);

    internal static void SaveArtistInfo(bool enabled) => Write(KeyArtistInfo, enabled);

    internal static bool LoadAlbumInfo() => LoadInternetArtistArt() && Read(KeyAlbumInfo, true);

    internal static void SaveAlbumInfo(bool enabled) => Write(KeyAlbumInfo, enabled);

    internal static bool LoadSimilarArtists() => LoadInternetArtistArt() && Read(KeySimilarArtists, false);

    internal static void SaveSimilarArtists(bool enabled) => Write(KeySimilarArtists, enabled);

    // Animated album and artist art from Apple Music. Only applies when internet artist art is on.
    internal static bool LoadAnimatedArt() => ReadFlagDefaultOn(KeyAnimatedArt);

    internal static void SaveAnimatedArt(bool enabled) => Write(KeyAnimatedArt, enabled);


    internal static void ClearResumePositions() => Values.Remove(KeyResumePositions);

    // Last known playback position per file, stored as "path\tmilliseconds" lines. Capped so the setting stays small.
    internal static Dictionary<string, long> LoadResumePositions()
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var raw = Read<string?>(KeyResumePositions, null, s => s);
            if (string.IsNullOrEmpty(raw)) return result;
            foreach (var line in raw.Split('\n'))
            {
                var tab = line.LastIndexOf('\t');
                if (tab <= 0) continue;
                if (long.TryParse(line.AsSpan(tab + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var ms))
                    result[line[..tab]] = ms;
            }
        }
        catch (Exception ex) { LogFailure("Could not read per-file positions", ex); }
        return result;
    }

    internal static void SaveResumePositions(IEnumerable<KeyValuePair<string, long>> positions)
    {
        var lines = positions
            .Where(p => !p.Key.Contains('\t') && !p.Key.Contains('\n'))
            .TakeLast(MaxResumePositions)
            .Select(p => $"{p.Key}\t{p.Value.ToString(CultureInfo.InvariantCulture)}");
        Write(KeyResumePositions, string.Join("\n", lines));
    }

    internal static int LoadVolume() => Read(KeyVolume, 100, v => Math.Clamp(v, 0, 100));

    internal static void SaveVolume(int volume) => Write(KeyVolume, Math.Clamp(volume, 0, 100));

    // Extra gain above 100%, in steps of 25 (0 = off, 100 = up to 200% of the original volume).
    internal static int LoadVolumeBoostPercent() =>
        Read(KeyVolumeBoostPercent, 0, v => Math.Clamp((int)Math.Round(v / 25.0) * 25, 0, MaxVolumeBoostPercent));

    internal static void SaveVolumeBoostPercent(int percent) =>
        Write(KeyVolumeBoostPercent, Math.Clamp((int)Math.Round(percent / 25.0) * 25, 0, MaxVolumeBoostPercent));

    // Values: "never", "always", "launch".
    internal static string LoadAutoResize() =>
        Read<string?>(KeyAutoResize, null, s => s is "never" or "always" or "launch" ? s : null) ?? "never";

    internal static void SaveAutoResize(string mode) => Write(KeyAutoResize, mode);

    internal static (bool ShowMenu, bool ShowProperties, bool ShowConvert) LoadAmmContextMenu()
    {
        try
        {
            var v = Values;
            return (ReadFlagDefaultOn(v, KeyAmmShowContextMenu),
                    ReadFlagDefaultOn(v, KeyAmmShowProperties),
                    ReadFlagDefaultOn(v, KeyAmmShowConvert));
        }
        catch (Exception ex) { LogFailure("Could not read AMM menu settings", ex); return (true, true, true); }
    }

    internal static void SaveAmmContextMenu(bool showMenu, bool showProperties, bool showConvert)
    {
        try
        {
            var v = Values;
            v[KeyAmmShowContextMenu] = showMenu;
            v[KeyAmmShowProperties] = showProperties;
            v[KeyAmmShowConvert] = showConvert;
        }
        catch (Exception ex) { LogFailure("Could not save AMM menu settings", ex); }
    }

    // Colours are on for every source except the built-in visualiser palette.
    internal static bool LoadUseAlbumArtVisualiserColors() => LoadVisualiserColourSource() != "BuiltIn";

    internal static void SaveUseAlbumArtVisualiserColors(bool value) =>
        SaveVisualiserColourSource(value ? "AlbumArt" : "BuiltIn");

    // Values: "AlbumArt", "SystemAccent", "BuiltIn", "Custom".
    internal static string LoadVisualiserColourSource() => Read(KeyVisualiserColourSource, DefaultColourSource);

    internal static void SaveVisualiserColourSource(string value) => Write(KeyVisualiserColourSource, value);

    // Stored as comma-separated #RRGGBB values; between 1 and 8 entries.
    internal static List<string> LoadCustomVisualiserColours()
    {
        if (Read<string?>(KeyCustomVisualiserColours, null) is { } s)
        {
            var parts = s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > 0) return parts.Take(8).ToList();
        }
        return new List<string> { DefaultCustomColour };
    }

    internal static void SaveCustomVisualiserColours(IEnumerable<string> colours)
    {
        var list = colours.Take(8).ToList();
        if (list.Count == 0) list.Add(DefaultCustomColour);
        Write(KeyCustomVisualiserColours, string.Join(",", list));
    }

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

    // Reads the single library folder list. Older builds kept music and video folders under separate keys, so both are merged.
    internal static List<string> LoadLibraryFolders()
    {
        if (!Values.ContainsKey(KeyLibraryFolders) && !Values.ContainsKey(KeyMusicLibraryFolders) && !Values.ContainsKey(KeyVideoLibraryFolders))
        {
            var seeded = new List<string>();
            AddIfPresent(seeded, Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
            AddIfPresent(seeded, Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
            return seeded;
        }

        var folders = ReadFolderKey(KeyLibraryFolders)
            .Concat(ReadFolderKey(KeyMusicLibraryFolders))
            .Concat(ReadFolderKey(KeyVideoLibraryFolders))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return folders;
    }

    internal static void SaveLibraryFolders(List<string> folders)
    {
        Write(KeyLibraryFolders, string.Join('\n', folders));
        Values.Remove(KeyMusicLibraryFolders);
        Values.Remove(KeyVideoLibraryFolders);
    }

    private static IEnumerable<string> ReadFolderKey(string key) =>
        (Read<string?>(key, null) ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void AddIfPresent(List<string> folders, string path)
    {
        if (!string.IsNullOrWhiteSpace(path)) folders.Add(path);
    }

    internal static bool LoadLyricsInternetFallback() => ReadFlagDefaultOn(KeyLyricsInternetFallback);

    internal static void SaveLyricsInternetFallback(bool value) => Write(KeyLyricsInternetFallback, value);

    internal static bool LoadLyricsLrclib() => ReadFlagDefaultOn(KeyLyricsLrclib);

    internal static void SaveLyricsLrclib(bool value) => Write(KeyLyricsLrclib, value);

    internal static bool LoadLyricsUnison() => ReadFlagDefaultOn(KeyLyricsUnison);

    internal static void SaveLyricsUnison(bool value) => Write(KeyLyricsUnison, value);

    internal static bool LoadLyricsEmbed() => Read(KeyLyricsEmbed, false);

    internal static void SaveLyricsEmbed(bool value) => Write(KeyLyricsEmbed, value);

    internal static bool LoadEmbedExternalSubtitles() => Read(KeyEmbedExternalSubtitles, false);

    internal static void SaveEmbedExternalSubtitles(bool value) => Write(KeyEmbedExternalSubtitles, value);

    internal static bool LoadCrossfadeEnabled() => Read(KeyCrossfadeEnabled, false);

    internal static void SaveCrossfadeEnabled(bool value) => Write(KeyCrossfadeEnabled, value);

    internal static int LoadCrossfadeSeconds() =>
        Read(KeyCrossfadeSeconds, DefaultCrossfadeSeconds, s => Math.Clamp(s, MinCrossfadeSeconds, MaxCrossfadeSeconds));

    internal static void SaveCrossfadeSeconds(int seconds) =>
        Write(KeyCrossfadeSeconds, Math.Clamp(seconds, MinCrossfadeSeconds, MaxCrossfadeSeconds));

    internal static int NormalizeSeekSeconds(int seconds, int fallback) =>
        Array.IndexOf(SupportedSeekSeconds, seconds) >= 0 ? seconds : fallback;

    internal static int LoadSeekBackSeconds() =>
        Read(KeySeekBackSeconds, DefaultSeekBackSeconds, s => NormalizeSeekSeconds(s, DefaultSeekBackSeconds));

    internal static void SaveSeekBackSeconds(int seconds) =>
        Write(KeySeekBackSeconds, NormalizeSeekSeconds(seconds, DefaultSeekBackSeconds));

    internal static int LoadSeekForwardSeconds() =>
        Read(KeySeekForwardSeconds, DefaultSeekForwardSeconds, s => NormalizeSeekSeconds(s, DefaultSeekForwardSeconds));

    internal static void SaveSeekForwardSeconds(int seconds) =>
        Write(KeySeekForwardSeconds, NormalizeSeekSeconds(seconds, DefaultSeekForwardSeconds));

    internal static (int Width, int Height)? LoadWindowSize()
    {
        try
        {
            var v = Values;
            if (v.TryGetValue(KeyWindowWidth, out var w) && w is int width
                && v.TryGetValue(KeyWindowHeight, out var h) && h is int height
                && width >= MinWindowWidth && height >= MinWindowHeight)
                    return (width, height);
                }
                catch (Exception ex) { LogFailure("Could not read window size", ex); }
        return null;
    }

    internal static void SaveWindowSize(int width, int height)
    {
        try
        {
            var v = Values;
            v[KeyWindowWidth] = width;
            v[KeyWindowHeight] = height;
        }
        catch (Exception ex) { LogFailure("Could not save window size", ex); }
    }

    internal static bool LoadHasSeenWelcome() => Read(KeyHasSeenWelcome, false);

    internal static void SaveHasSeenWelcome() => Write(KeyHasSeenWelcome, true);

    internal static bool IsComponentEnabled(string key) => Read($"Component.{key}.Enabled", true);
}