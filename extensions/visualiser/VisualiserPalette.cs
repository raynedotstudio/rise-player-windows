using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace Rise.Visualiser;

internal static class VisualiserPalette
{
    internal const int PaletteSize = 8;

    // Builds the colour palette for a non-album-art source. Returns null for built-in colours.
    internal static (byte R, byte G, byte B)[]? BuildFromSource(string source, IReadOnlyList<string> customColours)
    {
        switch (source)
        {
            case "SystemAccent":
                try
                {
                    var accent = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
                    return AccentShades(accent.R, accent.G, accent.B);
                }
                catch (Exception ex)
                {
                    // UISettings can fail with several WinRT errors. The effect's own colours are used instead.
                    Debug.WriteLine($"Visualiser accent colour unavailable: {ex.Message}");
                    return null;
                }
            case "Custom":
                var parsed = customColours
                    .Select(TryParseHex)
                    .Where(c => c.HasValue)
                    .Select(c => c!.Value)
                    .Take(PaletteSize)
                    .ToArray();
                return parsed.Length > 0 ? parsed : null;
            default:
                return null;
        }
    }

    // Extracts a palette from album-art bytes, most common colour first. Returns null on failure.
    internal static async Task<(byte R, byte G, byte B)[]?> ExtractFromAlbumArtAsync(byte[]? albumArt)
    {
        if (albumArt == null || albumArt.Length == 0) return null;
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(albumArt);
                await writer.StoreAsync();
            }
            stream.Seek(0);
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            var transform = new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = 16, ScaledHeight = 16 };
            var pixelProvider = await decoder.GetPixelDataAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                transform,
                Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
                Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
            var bytes = pixelProvider.DetachPixelData();
            var samples = new List<(double R, double G, double B)>();
            for (int i = 0; i + 3 < bytes.Length; i += 4)
            {
                byte b = bytes[i], g = bytes[i + 1], r = bytes[i + 2];
                int max = Math.Max(r, Math.Max(g, b));
                int min = Math.Min(r, Math.Min(g, b));
                if (max > 35 && max - min > 20)
                    samples.Add((r, g, b));
            }
            if (samples.Count == 0)
            {
                for (int i = 0; i + 3 < bytes.Length; i += 4)
                    samples.Add((bytes[i + 2], bytes[i + 1], bytes[i]));
            }
            return ExtractPalette(samples, PaletteSize);
        }
        catch (Exception ex)
        {
            // Covers come from arbitrary files and the decoder reports bad ones with many WinRT errors. No palette is a normal result.
            Debug.WriteLine($"Visualiser album-art palette failed: {ex.Message}");
            return null;
        }
    }

    // Shades of one hue: lighter, darker and more saturated variants of the accent.
    private static (byte R, byte G, byte B)[] AccentShades(byte r, byte g, byte b)
    {
        RgbToHsv(r, g, b, out var h, out var s, out var v);
        var shades = new List<(byte, byte, byte)>();
        double[] values = { 1.0, 0.85, 0.7, 0.55, 1.0, 0.8, 0.6, 0.4 };
        double[] sats = { 1.0, 0.9, 1.0, 0.85, 0.6, 0.7, 0.5, 0.8 };
        for (var i = 0; i < PaletteSize; i++)
        {
            var (sr, sg, sb) = HsvToRgb(h, Math.Max(0.2, s * sats[i]), Math.Clamp(v * values[i] + (i >= 4 ? 0.15 : 0), 0.25, 1.0));
            shades.Add((sr, sg, sb));
        }
        return shades.ToArray();
    }

    private static (byte R, byte G, byte B)? TryParseHex(string hex)
    {
        var text = hex.TrimStart('#');
        if (text.Length == 8) text = text[2..];
        if (text.Length != 6) return null;
        return uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)
            : null;
    }

    private static void RgbToHsv(byte r, byte g, byte b, out double h, out double s, out double v)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
        double d = max - min;
        v = max;
        s = max <= 0 ? 0 : d / max;
        if (d <= 0) { h = 0; return; }
        if (max == rf) h = ((gf - bf) / d) % 6;
        else if (max == gf) h = (bf - rf) / d + 2;
        else h = (rf - gf) / d + 4;
        h *= 60;
        if (h < 0) h += 360;
    }

    // h is in degrees, from 0 up to but not including 360. s and v are 0 to 1.
    internal static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c;
        (double r1, double g1, double b1) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return ((byte)Math.Clamp((r1 + m) * 255, 0, 255), (byte)Math.Clamp((g1 + m) * 255, 0, 255), (byte)Math.Clamp((b1 + m) * 255, 0, 255));
    }

    // Simple k-means over RGB samples; returns cluster centres ordered by cluster size.
    private static (byte R, byte G, byte B)[]? ExtractPalette(List<(double R, double G, double B)> samples, int k)
    {
        if (samples.Count == 0) return null;
        k = Math.Min(k, samples.Count);

        var centres = new (double R, double G, double B)[k];
        for (int c = 0; c < k; c++)
            centres[c] = samples[(int)((long)c * samples.Count / k)];

        var assignment = new int[samples.Count];
        var counts = new int[k];
        for (int iter = 0; iter < 8; iter++)
        {
            for (int s = 0; s < samples.Count; s++)
            {
                var p = samples[s];
                int best = 0;
                double bestDist = double.MaxValue;
                for (int c = 0; c < k; c++)
                {
                    var dr = p.R - centres[c].R;
                    var dg = p.G - centres[c].G;
                    var db = p.B - centres[c].B;
                    var d = dr * dr + dg * dg + db * db;
                    if (d < bestDist) { bestDist = d; best = c; }
                }
                assignment[s] = best;
            }

            var sums = new (double R, double G, double B)[k];
            Array.Clear(counts);
            for (int s = 0; s < samples.Count; s++)
            {
                var a = assignment[s];
                sums[a].R += samples[s].R;
                sums[a].G += samples[s].G;
                sums[a].B += samples[s].B;
                counts[a]++;
            }
            for (int c = 0; c < k; c++)
            {
                if (counts[c] == 0) continue;
                centres[c] = (sums[c].R / counts[c], sums[c].G / counts[c], sums[c].B / counts[c]);
            }
        }

        return Enumerable.Range(0, k)
            .Where(c => counts[c] > 0)
            .OrderByDescending(c => counts[c])
            .Select(c => ((byte)centres[c].R, (byte)centres[c].G, (byte)centres[c].B))
            .ToArray();
    }
}
