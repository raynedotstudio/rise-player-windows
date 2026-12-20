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
        PlayerSettings.AccentColourChanged -= Apply;
        PlayerSettings.AccentColourChanged += Apply;
        PlayerSettings.AppThemeChanged -= OnAppThemeChanged;
        PlayerSettings.AppThemeChanged += OnAppThemeChanged;
        Apply(PlayerSettings.LoadAccentColour());
    }

    private static void OnAppThemeChanged(ElementTheme _) => Apply(PlayerSettings.LoadAccentColour());

    internal static void UpdateFromPage(Color? color)
    {
        lastPageColor = color;
        if (string.Equals(PlayerSettings.LoadAccentColour(), PlayerSettings.AccentColourAdaptive, StringComparison.Ordinal))
            Apply(PlayerSettings.AccentColourAdaptive);
    }

    internal static async Task UpdateFromAlbumArtElementAsync(UIElement element)
    {
        var mode = PlayerSettings.LoadAccentColour();
        if (!string.Equals(mode, PlayerSettings.AccentColourAlbumArt, StringComparison.Ordinal) &&
            !(string.Equals(mode, PlayerSettings.AccentColourAdaptive, StringComparison.Ordinal) && lastPageColor is null))
            return;

        var sampled = await ArtistArtColor.SampleVibrantAccentAsync(element);
        if (sampled is { } color)
            ApplyPalette(FromBaseColor(color));
    }

    internal static void UpdateFromMedia(MediaProperties? properties)
    {
        lastMedia = properties;
        var mode = PlayerSettings.LoadAccentColour();
        if (string.Equals(mode, PlayerSettings.AccentColourAlbumArt, StringComparison.Ordinal) ||
            (string.Equals(mode, PlayerSettings.AccentColourAdaptive, StringComparison.Ordinal) && lastPageColor is null))
        {
            var version = ++mediaVersion;
            _ = ApplyFromMediaAsync(properties, version);
        }
    }

    internal static void Apply(string? setting)
    {
        try
        {
            if (string.Equals(setting, PlayerSettings.AccentColourAdaptive, StringComparison.Ordinal))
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

            if (string.Equals(setting, PlayerSettings.AccentColourAlbumArt, StringComparison.Ordinal))
            {
                var version = ++mediaVersion;
                _ = ApplyFromMediaAsync(lastMedia, version);
                return;
            }

            ++mediaVersion;
            var palette = string.IsNullOrWhiteSpace(setting) || string.Equals(setting, PlayerSettings.AccentColourSystem, StringComparison.Ordinal)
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
            if (properties is { IsVideo: false })
            {
                if (properties.AlbumArt is { Length: > 0 } bytes)
                {
                    extracted = await ArtistArtColor.VibrantAccentAsync(bytes).ConfigureAwait(false);
                }
                else if (!string.IsNullOrWhiteSpace(properties.Path))
                {
                    var uri = await AlbumCardArtwork.LoadForPathAsync(properties.Path, PlayerSettingsStore.Instance.CacheAlbumArt).ConfigureAwait(false);
                    if (uri is not null)
                        extracted = await ArtistArtColor.VibrantAccentAsync(uri).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        if (version != mediaVersion) return;

        void ApplyOnUi()
        {
            if (version != mediaVersion) return;
            ApplyPalette(extracted is { } color ? FromBaseColor(color) : FromSystem());
        }

        if (uiDispatcher is not null)
            uiDispatcher.TryEnqueue(ApplyOnUi);
        else
            ApplyOnUi();
    }

    private static bool IsDarkActive()
    {
        var saved = PlayerSettings.LoadTheme();
        return saved switch
        {
            ElementTheme.Dark => true,
            ElementTheme.Light => false,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Dark,
        };
    }

    private static void ApplyPalette(AccentPalette palette)
    {
        try
        {
            var app = Application.Current;
            if (app?.Resources is null) return;

            var dark = IsDarkActive();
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
        var (l, a, b) = ArtistArtColor.SrgbToOklab(c);

        // Match Windows 11 perceptual accent shades: deeper in light mode, brighter & vivid in dark mode.
        var light1 = ArtistArtColor.OklabToSrgb(Math.Clamp(Math.Max(l + 0.10, 0.68), 0.68, 0.84), a, b);
        var light2 = ArtistArtColor.OklabToSrgb(Math.Clamp(Math.Max(l + 0.20, 0.76), 0.76, 0.88), a, b);
        var light3 = ArtistArtColor.OklabToSrgb(Math.Clamp(Math.Max(l + 0.26, 0.82), 0.82, 0.92), a, b);
        var dark1 = ArtistArtColor.OklabToSrgb(Math.Clamp(Math.Min(l - 0.045, 0.53), 0.30, 0.53), a, b);
        var dark2 = ArtistArtColor.OklabToSrgb(Math.Clamp(Math.Min(l - 0.09, 0.48), 0.25, 0.48), a, b);
        var dark3 = ArtistArtColor.OklabToSrgb(Math.Clamp(Math.Min(l - 0.14, 0.42), 0.20, 0.42), a, b);

        return new AccentPalette(c, light1, light2, light3, dark1, dark2, dark3);
    }
}
