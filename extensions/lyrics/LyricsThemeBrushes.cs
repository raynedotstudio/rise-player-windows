using System;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Rise.Lyrics;

// Finds the player's theme brushes for the theme an element is showing, which can differ from the app's theme.
internal static class LyricsThemeBrushes
{
    // Null when the brush is missing. Never throws, because callers run inside event handlers.
    internal static Brush? Find(FrameworkElement scope, string key)
    {
        try
        {
            var isDark = scope.ActualTheme == ElementTheme.Dark
                || (scope.ActualTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
            if (FindThemeBrush(Application.Current.Resources, isDark, key) is { } themed)
                return themed;

            return key switch
            {
                "TextFillColorPrimaryBrush" => new SolidColorBrush(isDark ? Colors.White : Windows.UI.Color.FromArgb(0xE4, 0, 0, 0)),
                "TextFillColorSecondaryBrush" => new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(0xC5, 255, 255, 255) : Windows.UI.Color.FromArgb(0x9E, 0, 0, 0)),
                "AccentTextFillColorPrimaryBrush" => new SolidColorBrush(isDark ? Windows.UI.Color.FromArgb(255, 0x60, 0xCD, 0xFF) : Windows.UI.Color.FromArgb(255, 0x00, 0x5F, 0xB8)),
                _ => Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null,
            };
        }
        catch (Exception ex)
        {
            // Resource lookups can fail with WinRT errors while the theme is being swapped.
            Debug.WriteLine($"Lyrics brush '{key}' lookup failed: {ex.Message}");
            return null;
        }
    }

    private static Brush? FindThemeBrush(ResourceDictionary dict, bool isDark, string key)
    {
        var primaryKey = isDark ? "Dark" : "Light";
        if (TryGetThemeDictionaryBrush(dict, primaryKey, key) is { } primary)
            return primary;
        if (isDark && TryGetThemeDictionaryBrush(dict, "Default", key) is { } def)
            return def;

        for (var i = dict.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (FindThemeBrush(dict.MergedDictionaries[i], isDark, key) is { } mergedBrush)
                return mergedBrush;
        }

        return null;
    }

    private static Brush? TryGetThemeDictionaryBrush(ResourceDictionary dict, string themeKey, string key) =>
        dict.ThemeDictionaries.TryGetValue(themeKey, out var themeObj) &&
        themeObj is ResourceDictionary themeDict &&
        themeDict.TryGetValue(key, out var value)
            ? value as Brush
            : null;
}
