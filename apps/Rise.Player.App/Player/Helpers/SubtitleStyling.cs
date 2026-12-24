using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using System;
using System.Numerics;

namespace Rise.App.Player;

// Shared by the live subtitle overlay and the settings preview so both render identically.
internal static class SubtitleStyling
{
    // mpv sizes are in its own scale; this keeps the overlay text close to the previous look.
    internal const double SizeScale = 0.4;

    internal static Windows.UI.Color ParseColour(string hex)
    {
        var value = Convert.ToUInt32(hex.TrimStart('#'), 16);
        return Windows.UI.Color.FromArgb(0xFF, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    internal static Windows.UI.Color ColourWithOpacity(string hex, int opacityPercent)
    {
        var colour = ParseColour(hex);
        return Windows.UI.Color.FromArgb((byte)Math.Round(opacityPercent / 100.0 * 255), colour.R, colour.G, colour.B);
    }

    // Applies the text, outline and shadow-copy properties to a foreground/shadow text pair.
    internal static void ApplyText(TextBlock text, TextBlock shadowText, TranslateTransform shadowOffset, SubtitleStyle style)
    {
        text.FontSize = style.FontSize * SizeScale;
        text.Foreground = new SolidColorBrush(ParseColour(style.TextColour));
        text.FontFamily = string.IsNullOrWhiteSpace(style.FontFamily) ? new FontFamily("Segoe UI") : new FontFamily(style.FontFamily);
        shadowText.FontSize = text.FontSize;
        shadowText.FontFamily = text.FontFamily;
        // Outline is drawn as an unoffset copy in the outline colour; otherwise the drop shadow is a blurred Composition effect.
        shadowText.Foreground = new SolidColorBrush(style.Outline ? ParseColour(style.OutlineColour) : ParseColour("#000000"));
        shadowText.Opacity = style.Outline ? 1 : 0;
        shadowOffset.X = style.Outline ? 0 : style.ShadowDepth;
        shadowOffset.Y = style.Outline ? 0 : style.ShadowDepth;
    }

    internal static Brush BoxBackground(SubtitleStyle style) =>
        style.Background
            ? new SolidColorBrush(ColourWithOpacity(style.BackgroundColour, style.BackgroundOpacity))
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    // A real blur needs a Composition effect; the offset text copy alone reads as a hard edge.
    internal static void ApplyDropShadow(UIElement element, SubtitleStyle style)
    {
        var compositor = ElementCompositionPreview.GetElementVisual(element).Compositor;
        if (style.Outline || style.ShadowDepth <= 0)
        {
            ElementCompositionPreview.SetElementChildVisual(element, null);
            return;
        }

        var shadow = compositor.CreateDropShadow();
        shadow.Color = ParseColour("#000000");
        shadow.Opacity = 0.8f;
        shadow.BlurRadius = (float)Math.Max(0, style.BlurRadius);
        shadow.Offset = new Vector3((float)style.ShadowDepth, (float)style.ShadowDepth, 0);
        var shadowVisual = compositor.CreateSpriteVisual();
        shadowVisual.Brush = compositor.CreateColorBrush(Microsoft.UI.Colors.Transparent);
        shadowVisual.Shadow = shadow;
        ElementCompositionPreview.SetElementChildVisual(element, shadowVisual);
    }
}
