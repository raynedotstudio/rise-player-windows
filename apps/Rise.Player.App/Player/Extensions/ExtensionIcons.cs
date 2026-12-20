using System;
using System.IO;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Rise.App.Player.Extensions;

// Builds the icon an extension shows: its PNG when it ships one, otherwise its Segoe Fluent glyph.
internal static class ExtensionIcons
{
    // Returns an image source for a PNG file on disk, or null if the file is missing.
    public static ImageSource? FromPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        return new BitmapImage(new Uri(path))
        {
            DecodePixelWidth = 64,
            DecodePixelType = DecodePixelType.Logical,
        };
    }

    // Returns a FontIcon for a glyph, or null if the glyph is missing or invalid.
    public static IconElement? FromGlyph(string? glyph)
    {
        return string.IsNullOrEmpty(glyph) ? null : new FontIcon { Glyph = glyph };
    }

    // Prefers the PNG, then the glyph, then null.
    public static IconElement? Create(string? iconPath, string? glyph)
    {
        var source = FromPath(iconPath);
        return source is not null ? new ImageIcon { Source = source } : FromGlyph(glyph);
    }
}
