using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Rise.App.Player.Controls;

/// <summary>
/// Builds the icon for a music source: the service's logo when it has one, otherwise a Segoe Fluent glyph.
/// </summary>
internal static class ServiceIcons
{
    // The logos are large; decoding them at icon size keeps them sharp at 200% scale without the memory cost.
    private const int DecodeSize = 64;

    // One decoded image per logo, shared by every icon and source logo that shows it. Used on the UI thread only.
    private static readonly Dictionary<string, ImageSource> Logos = new(StringComparer.Ordinal);

    public static ImageSource LogoSource(string logo)
    {
        if (!Logos.TryGetValue(logo, out var source))
        {
            source = new BitmapImage(new Uri(logo))
            {
                DecodePixelWidth = DecodeSize,
                DecodePixelType = DecodePixelType.Logical,
            };
            Logos[logo] = source;
        }
        return source;
    }

    public static IconElement Create(string? logo, string? glyph) =>
        string.IsNullOrEmpty(logo) ? new FontIcon { Glyph = glyph ?? string.Empty } : FromLogo(logo);

    public static IconElement FromLogo(string logo) => new ImageIcon { Source = LogoSource(logo) };
}
