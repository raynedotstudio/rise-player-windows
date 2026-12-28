using System;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Rise.App.Player.Services;

/// <summary>
/// Applies a custom, album-art, or Windows-default accent colour across the app's live resource dictionaries
/// so controls update immediately without restarting.
/// </summary>
internal static class AccentColourService
{
    private readonly record struct AccentPalette(
        Color Base,
        Color Light1,
        Color Light2,
        Color Light3,
        Color Dark1,
        Color Dark2,
        Color Dark3);

    private static MediaProperties? lastMedia;
    private static Color? lastPageColor;
    private static DispatcherQueue? uiDispatcher;
    private static int mediaVersion;

    internal static void Initialize()
    {
        uiDispatcher ??= DispatcherQueue.GetForCurrentThread();
        PlayerSettingsStore.Instance.AccentColourChanged -= Apply;
        PlayerSettingsStore.Instance.AccentColourChanged += Apply;
        PlayerSettingsStore.Instance.AppThemeChanged -= OnAppThemeChanged;
        PlayerSettingsStore.Instance.AppThemeChanged += OnAppThemeChanged;
        Apply(PlayerSettingsStore.Instance.AccentColour);
    }

    private static void OnAppThemeChanged(ElementTheme _) => Apply(PlayerSettingsStore.Instance.AccentColour);

    internal static void UpdateFromPage(Color? color)
    {
        lastPageColor = color;
        if (string.Equals(PlayerSettingsStore.Instance.AccentColour, PlayerSettingsStore.AccentColourAdaptive, StringComparison.Ordinal))
            Apply(PlayerSettingsStore.AccentColourAdaptive);
    }

    internal static void UpdateFromMedia(MediaProperties? properties)
    {
        lastMedia = properties;
        var mode = PlayerSettingsStore.Instance.AccentColour;
        if (string.Equals(mode, PlayerSettingsStore.AccentColourAlbumArt, StringComparison.Ordinal) ||
            (string.Equals(mode, PlayerSettingsStore.AccentColourAdaptive, StringComparison.Ordinal) && lastPageColor is null))
        {
            var version = ++mediaVersion;
            _ = ApplyFromMediaAsync(properties, version);
        }
    }

    internal static void Apply(string? setting)
    {
        try
        {
            if (string.Equals(setting, PlayerSettingsStore.AccentColourAdaptive, StringComparison.Ordinal))
            {
                if (lastPageColor is { } pageColor)
                {
                    ++mediaVersion;
                    ApplyPalette(FromBaseColor(pageColor));
                    return;
                }
                var adaptiveVersion = ++mediaVersion;
                _ = ApplyFromMediaAsync(lastMedia, adaptiveVersion);
                return;
            }

            if (string.Equals(setting, PlayerSettingsStore.AccentColourAlbumArt, StringComparison.Ordinal))
            {
                var version = ++mediaVersion;
                _ = ApplyFromMediaAsync(lastMedia, version);
                return;
            }

            ++mediaVersion;
            var palette = string.IsNullOrWhiteSpace(setting) || string.Equals(setting, PlayerSettingsStore.AccentColourSystem, StringComparison.Ordinal)
                ? FromSystem()
                : FromBaseColor(SubtitleStyling.ParseColour(setting));
            ApplyPalette(palette);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static async Task ApplyFromMediaAsync(MediaProperties? properties, int version)
    {
        Color? extracted = null;
        try
        {
            var (rawColor, _) = await ArtistArtColor.ExtractMediaAccentAsync(
                properties,
                PlayerSettingsStore.Instance.CacheVideoThumbnails,
                PlayerSettingsStore.Instance.CacheAlbumArt).ConfigureAwait(false);
            extracted = rawColor;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        if (version != mediaVersion) return;

        void ApplyOnUi()
        {
            if (version != mediaVersion) return;
            ApplyPalette(extracted is { } color ? FromBaseColor(color) : FromSystem(), onlyIfNew: true);
        }

        if (uiDispatcher is not null)
            uiDispatcher.TryEnqueue(ApplyOnUi);
        else
            ApplyOnUi();
    }

    private static bool IsDarkActive()
    {
        var saved = PlayerSettingsStore.Instance.Theme;
        return saved switch
        {
            ElementTheme.Dark => true,
            ElementTheme.Light => false,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Dark,
        };
    }

    private static (AccentPalette Palette, bool IsDark)? shown;

    private static void ApplyPalette(AccentPalette palette, bool onlyIfNew = false)
    {
        try
        {
            var app = Application.Current;
            if (app?.Resources is null) return;

            var dark = IsDarkActive();
            if (onlyIfNew && shown == (palette, dark)) return;
            shown = (palette, dark);
            app.Resources["SystemAccentColor"] = dark ? palette.Light2 : palette.Dark1;
            app.Resources["SystemAccentColorLight1"] = palette.Light1;
            app.Resources["SystemAccentColorLight2"] = palette.Light2;
            app.Resources["SystemAccentColorLight3"] = palette.Light3;
            app.Resources["SystemAccentColorDark1"] = palette.Dark1;
            app.Resources["SystemAccentColorDark2"] = palette.Dark2;
            app.Resources["SystemAccentColorDark3"] = palette.Dark3;

            ApplyBrushes(app.Resources, palette, isDark: dark);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }

    private static void ApplyBrushes(ResourceDictionary dict, AccentPalette p, bool? isDark)
    {
        var dark = isDark ?? (Application.Current.RequestedTheme == ApplicationTheme.Dark);
        var fillPrimary = dark ? p.Light2 : p.Dark1;
        var textPrimary = dark ? p.Light3 : p.Dark2;

        SetBrush(dict, "AccentFillColorDefaultBrush", fillPrimary);
        SetBrush(dict, "AccentFillColorSecondaryBrush", WithAlpha(fillPrimary, 230));
        SetBrush(dict, "AccentFillColorTertiaryBrush", WithAlpha(fillPrimary, 204));
        SetBrush(dict, "AccentFillColorSelectedTextBackgroundBrush", p.Base);
        SetBrush(dict, "AccentTextFillColorPrimaryBrush", textPrimary);
        SetBrush(dict, "AccentTextFillColorSecondaryBrush", textPrimary);
        SetBrush(dict, "AccentTextFillColorTertiaryBrush", fillPrimary);
        SetBrush(dict, "SystemControlHighlightAccentBrush", p.Base);
        SetBrush(dict, "SystemControlForegroundAccentBrush", p.Base);
        SetBrush(dict, "SystemControlBackgroundAccentBrush", p.Base);

        foreach (var entry in dict.ThemeDictionaries)
        {
            if (entry.Value is not ResourceDictionary themeDict) continue;
            if (entry.Key is string hc && string.Equals(hc, "HighContrast", StringComparison.OrdinalIgnoreCase)) continue;

            var themeDark = entry.Key is string key
                ? string.Equals(key, "Light", StringComparison.OrdinalIgnoreCase)
                    ? false
                    : string.Equals(key, "Dark", StringComparison.OrdinalIgnoreCase)
                        ? true
                        : (dict.ThemeDictionaries.ContainsKey("Dark") ? dark : true)
                : dark;
            ApplyBrushes(themeDict, p, themeDark);
        }

        foreach (var merged in dict.MergedDictionaries)
            ApplyBrushes(merged, p, isDark);
    }

    private static void SetBrush(ResourceDictionary dict, string key, Color color)
    {
        if (dict.TryGetValue(key, out var value) && value is SolidColorBrush brush)
            brush.Color = color;
    }

    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    private static AccentPalette FromSystem()
    {
        var ui = new UISettings();
        return new AccentPalette(
            ui.GetColorValue(UIColorType.Accent),
            ui.GetColorValue(UIColorType.AccentLight1),
            ui.GetColorValue(UIColorType.AccentLight2),
            ui.GetColorValue(UIColorType.AccentLight3),
            ui.GetColorValue(UIColorType.AccentDark1),
            ui.GetColorValue(UIColorType.AccentDark2),
            ui.GetColorValue(UIColorType.AccentDark3));
    }

    private static AccentPalette FromBaseColor(Color c)
    {
        // The Windows 11 shades: deeper in light mode, brighter and vivid in dark mode.
        var shades = ArtworkColours.ShadesOf(ArtistArtColor.ToRgb(c));
        return new AccentPalette(c,
            ArtistArtColor.FromRgb(shades.Light1), ArtistArtColor.FromRgb(shades.Light2), ArtistArtColor.FromRgb(shades.Light3),
            ArtistArtColor.FromRgb(shades.Dark1), ArtistArtColor.FromRgb(shades.Dark2), ArtistArtColor.FromRgb(shades.Dark3));
    }
}
