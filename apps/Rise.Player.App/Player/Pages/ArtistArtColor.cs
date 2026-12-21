using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace Rise.App.Player;

// Picks a muted colour from an artist photo to use as the page background when Apple Music has none.
internal static class ArtistArtColor
{
    private const uint SampleSize = 64;
    private const int AlphaThreshold = 128;
    private const int MinSaturation = 20;
    private const double MaxBrightness = 0.45;
    private const double LightTintAmount = 0.8;
    private const double DarkShadeAmount = 0.6;

    // Light theme gets a pale tint of the colour with black text; dark theme gets a deep shade with white text.
    public static (Color Background, Color Text) ForTheme(Color source, bool lightTheme) =>
        lightTheme
            ? (Mix(source, Microsoft.UI.Colors.White, LightTintAmount), Microsoft.UI.Colors.Black)
            : (Mix(source, Microsoft.UI.Colors.Black, DarkShadeAmount), Microsoft.UI.Colors.White);

    // Perceived brightness of the colour, used to decide whether the artwork reads as light or dark.
    public static bool IsLight(Color color) =>
        0.299 * color.R + 0.587 * color.G + 0.114 * color.B >= 128;

    private static Color Mix(Color from, Color to, double amount) => Color.FromArgb(
        255,
        (byte)(from.R + (to.R - from.R) * amount),
        (byte)(from.G + (to.G - from.G) * amount),
        (byte)(from.B + (to.B - from.B) * amount));

    // Flips accent theory for backgrounds: light tint in light mode (dark text), dark tint in dark mode (light text).
    public static Color BackgroundTint(Color? source, bool lightTheme)
    {
        if (source is not { } color)
            return lightTheme ? Color.FromArgb(255, 240, 240, 240) : Color.FromArgb(255, 32, 32, 32);

        var (l, a, b) = SrgbToOklab(color);
        var targetL = lightTheme
            ? Math.Clamp(Math.Max(l + 0.22, 0.78), 0.78, 0.88)
            : Math.Clamp(Math.Min(l - 0.08, 0.36), 0.22, 0.36);
        return OklabToSrgb(targetL, a, b);
    }

    public static async Task<Color> DominantAsync(byte[] bytes)
    {
        var fallback = Color.FromArgb(255, 32, 32, 32);
        if (bytes.Length == 0) return fallback;
        return await DominantFromStreamAsync(new MemoryStream(bytes), clampBrightness: true, fallback).ConfigureAwait(false) ?? fallback;
    }

    public static Task<Color?> VibrantAccentAsync(byte[] bytes)
    {
        if (bytes.Length == 0) return Task.FromResult<Color?>(null);
        return DominantFromStreamAsync(new MemoryStream(bytes), clampBrightness: false, fallback: null);
    }

    public static Task<Color?> VibrantAccentAsync(Uri image) =>
        LoadUriAndSampleAsync(image, clampBrightness: false, fallback: null);

    // Shared media colour extraction used by HubMediaBar and AccentColourService so adaptive/album-art
    // accent colours match the media bar's tint source everywhere in the app.
    public static async Task<(Color? Color, Uri? ArtworkUri)> ExtractMediaAccentAsync(
        MediaProperties? properties,
        bool cacheVideoThumbnails,
        bool cacheAlbumArt)
    {
        if (properties is null) return (null, null);
        if (properties.IsVideo)
        {
            var uri = await VideoThumbnailArtwork.LoadAsync(properties.Path, cacheVideoThumbnails).ConfigureAwait(false);
            return (uri is not null ? await VibrantAccentAsync(uri).ConfigureAwait(false) : null, uri);
        }
        if (properties.AlbumArt is { Length: > 0 } albumArt)
        {
            return (await VibrantAccentAsync(albumArt).ConfigureAwait(false), null);
        }
        if (!string.IsNullOrWhiteSpace(properties.Path))
        {
            var uri = await AlbumCardArtwork.LoadForPathAsync(properties.Path, cacheAlbumArt).ConfigureAwait(false);
            return (uri is not null ? await VibrantAccentAsync(uri).ConfigureAwait(false) : null, uri);
        }
        return (null, null);
    }

    // Uses CommunityToolkit Labs ColorPaletteSampler + AccentColorPaletteSelector on a live UIElement.
    public static async Task<Color?> SampleVibrantAccentAsync(UIElement source)
    {
        try
        {
            var sampler = new ColorPaletteSampler { Source = source };
            var selector = new AccentColorPaletteSelector();
            sampler.PaletteSelectors.Add(selector);
            await sampler.UpdatePaletteAsync();
            return selector.SelectedColors is { Count: > 0 } ? selector.SelectedColors[0] : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    public static async Task<Color> DominantAsync(Uri image) =>
        await LoadUriAndSampleAsync(image, clampBrightness: true, fallback: Color.FromArgb(255, 32, 32, 32)).ConfigureAwait(false)
        ?? Color.FromArgb(255, 32, 32, 32);

    private static async Task<Color?> LoadUriAndSampleAsync(Uri image, bool clampBrightness, Color? fallback)
    {
        try
        {
            Stream rawStream;
            if (image.Scheme is "http" or "https")
            {
                var bytes = await StreamingHttp.GetBytesAsync(image.AbsoluteUri, 4 * 1024 * 1024).ConfigureAwait(false);
                if (bytes is null || bytes.Length == 0) return fallback;
                rawStream = new MemoryStream(bytes);
            }
            else if (image.IsFile && File.Exists(image.LocalPath))
            {
                rawStream = File.OpenRead(image.LocalPath);
            }
            else
            {
                return fallback;
            }

            return await DominantFromStreamAsync(rawStream, clampBrightness, fallback).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return fallback;
        }
    }

    private static async Task<Color?> DominantFromStreamAsync(Stream rawStream, bool clampBrightness, Color? fallback)
    {
        try
        {
            using var owned = rawStream;
            using var input = owned.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input);
            var transform = new BitmapTransform
            {
                ScaledWidth = SampleSize,
                ScaledHeight = SampleSize,
                InterpolationMode = BitmapInterpolationMode.Linear,
            };
            var data = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            var pixels = data.DetachPixelData();

            if (!clampBrightness)
                return PickMostVibrant(pixels) ?? fallback;

            long r = 0, g = 0, b = 0;
            var count = 0;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] < AlphaThreshold) continue;
                byte pb = pixels[i], pg = pixels[i + 1], pr = pixels[i + 2];
                var max = Math.Max(pr, Math.Max(pg, pb));
                var min = Math.Min(pr, Math.Min(pg, pb));
                if (max - min < MinSaturation) continue;
                r += pr; g += pg; b += pb;
                count++;
            }

            if (count == 0) return fallback;

            var avg = Color.FromArgb(255, (byte)(r / count), (byte)(g / count), (byte)(b / count));

            // Map to a rich, dark perceptual Oklab shade so background surfaces stay readable without washing out colour.
            var (l, a, bChroma) = SrgbToOklab(avg);
            return OklabToSrgb(Math.Clamp(l * 0.45 + 0.16, 0.22, 0.38), a, bChroma);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return fallback;
        }
    }

    private static Color? PickMostVibrant(byte[] pixels)
    {
        var buckets = new Dictionary<int, (long R, long G, long B, int Count)>();
        var total = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < AlphaThreshold) continue;
            byte pb = pixels[i], pg = pixels[i + 1], pr = pixels[i + 2];
            var max = Math.Max(pr, Math.Max(pg, pb));
            var min = Math.Min(pr, Math.Min(pg, pb));
            if (max - min < MinSaturation) continue;

            var key = ((pr >> 3) << 10) | ((pg >> 3) << 5) | (pb >> 3);
            buckets.TryGetValue(key, out var acc);
            buckets[key] = (acc.R + pr, acc.G + pg, acc.B + pb, acc.Count + 1);
            total++;
        }

        if (buckets.Count == 0 || total == 0) return null;

        Color? best = null;
        double bestScore = -1;
        foreach (var acc in buckets.Values)
        {
            var r = (byte)(acc.R / acc.Count);
            var g = (byte)(acc.G / acc.Count);
            var b = (byte)(acc.B / acc.Count);
            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            var chroma = (max - min) / 255.0;
            var saturation = max == 0 ? 0 : (max - min) / (double)max;
            var weight = (double)acc.Count / total;
            var score = chroma * saturation * (0.4 + Math.Sqrt(weight));
            if (score > bestScore)
            {
                bestScore = score;
                best = Color.FromArgb(255, r, g, b);
            }
        }
        return best;
    }

    internal static (double L, double A, double B) SrgbToOklab(Color c)
    {
        double r = SrgbToLinear(c.R / 255.0);
        double g = SrgbToLinear(c.G / 255.0);
        double b = SrgbToLinear(c.B / 255.0);

        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);

        return (
            0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
            1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    internal static Color OklabToSrgb(double targetL, double a, double b)
    {
        // Binary-search chroma scale so out-of-gamut colours stay saturated without clipping to white/pastel.
        double lo = 0.0, hi = 1.0;
        for (var i = 0; i < 12; i++)
        {
            var mid = (lo + hi) * 0.5;
            var (r, g, bl) = OklabToLinearRgb(targetL, a * mid, b * mid);
            if (r >= -0.001 && r <= 1.001 && g >= -0.001 && g <= 1.001 && bl >= -0.001 && bl <= 1.001)
                lo = mid;
            else
                hi = mid;
        }

        var (lr, lg, lb) = OklabToLinearRgb(targetL, a * lo, b * lo);
        return Color.FromArgb(
            255,
            (byte)Math.Round(LinearToSrgb(Math.Clamp(lr, 0, 1)) * 255),
            (byte)Math.Round(LinearToSrgb(Math.Clamp(lg, 0, 1)) * 255),
            (byte)Math.Round(LinearToSrgb(Math.Clamp(lb, 0, 1)) * 255));
    }

    private static (double R, double G, double B) OklabToLinearRgb(double L, double a, double b)
    {
        double l_ = L + 0.3963377774 * a + 0.2158037573 * b;
        double m_ = L - 0.1055613458 * a - 0.0638541728 * b;
        double s_ = L - 0.0894841775 * a - 1.2914855480 * b;

        double l = l_ * l_ * l_;
        double m = m_ * m_ * m_;
        double s = s_ * s_ * s_;

        return (
            +4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
            -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
            -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
    }

    private static double SrgbToLinear(double c) =>
        c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    private static double LinearToSrgb(double c) =>
        c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1.0 / 2.4) - 0.055;
}
