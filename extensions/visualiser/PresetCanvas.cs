using System;

namespace Rise.Visualiser;

// Pixel operations the preset renderers draw with. Buffers are opaque BGRA, ClassicVisualiser.Width by Height.
internal static class PresetCanvas
{
    internal const int Width = ClassicVisualiser.Width;
    internal const int Height = ClassicVisualiser.Height;

    // Far enough off screen not to change a visible line, near enough that the line steps cannot overflow an int.
    private const int MaxCoordinate = 16_000;

    internal static float SampleBand(float[] levels, double t)
    {
        var f = Math.Clamp(t, 0, 1) * (levels.Length - 1);
        var b0 = (int)f;
        var b1 = Math.Min(levels.Length - 1, b0 + 1);
        return levels[b0] + (levels[b1] - levels[b0]) * (float)(f - b0);
    }

    internal static void Warp(uint[] pixels, uint[] feedback, float zoom, float rot, float dx, float dy, float sx, float sy, float cxNorm, float cyNorm, float decay)
    {
        Array.Copy(pixels, feedback, pixels.Length);
        var cx = cxNorm * Width;
        var cy = cyNorm * Height;
        var invZoomX = 1f / (zoom * sx);
        var invZoomY = 1f / (zoom * sy);
        var cos = MathF.Cos(rot);
        var sin = MathF.Sin(rot);
        var offX = dx * Width;
        var offY = dy * Height;
        var decayFixed = (uint)(decay * 256f);

        for (var y = 0; y < Height; y++)
        {
            var py = (y - cy - offY) * invZoomY;
            var row = y * Width;
            for (var x = 0; x < Width; x++)
            {
                var px = (x - cx - offX) * invZoomX;
                var sxCoord = (int)(px * cos - py * sin + cx);
                var syCoord = (int)(px * sin + py * cos + cy);
                if ((uint)sxCoord >= Width || (uint)syCoord >= Height)
                {
                    pixels[row + x] = 0xff000000u;
                    continue;
                }
                var c = feedback[syCoord * Width + sxCoord];
                if (c == 0xff000000u) { pixels[row + x] = 0xff000000u; continue; }
                var r = (((c >> 16) & 0xff) * decayFixed) >> 8;
                var g = (((c >> 8) & 0xff) * decayFixed) >> 8;
                var b = ((c & 0xff) * decayFixed) >> 8;
                pixels[row + x] = 0xff000000u | (r << 16) | (g << 8) | b;
            }
        }
    }

    internal static void Blur(uint[] pixels, uint[] feedback)
    {
        Array.Copy(pixels, feedback, pixels.Length);
        for (var y = 1; y < Height - 1; y++)
        {
            var row = y * Width;
            for (var x = 1; x < Width - 1; x++)
            {
                var c0 = feedback[row + x];
                var c1 = feedback[row + x - 1];
                var c2 = feedback[row + x + 1];
                var c3 = feedback[row - Width + x];
                var c4 = feedback[row + Width + x];
                var r = (((c0 >> 16) & 0xff) * 2 + ((c1 >> 16) & 0xff) + ((c2 >> 16) & 0xff) + ((c3 >> 16) & 0xff) + ((c4 >> 16) & 0xff)) / 6;
                var g = (((c0 >> 8) & 0xff) * 2 + ((c1 >> 8) & 0xff) + ((c2 >> 8) & 0xff) + ((c3 >> 8) & 0xff) + ((c4 >> 8) & 0xff)) / 6;
                var b = ((c0 & 0xff) * 2 + (c1 & 0xff) + (c2 & 0xff) + (c3 & 0xff) + (c4 & 0xff)) / 6;
                pixels[row + x] = 0xff000000u | (r << 16) | (g << 8) | b;
            }
        }
    }

    internal static void DrawBorder(uint[] pixels, double sizeNorm, uint color)
    {
        var thickness = Math.Clamp((int)(sizeNorm * 40), 1, 16);
        for (var t = 0; t < thickness; t++)
        {
            DrawLine(pixels, t, t, Width - 1 - t, t, color, false, false);
            DrawLine(pixels, t, Height - 1 - t, Width - 1 - t, Height - 1 - t, color, false, false);
            DrawLine(pixels, t, t, t, Height - 1 - t, color, false, false);
            DrawLine(pixels, Width - 1 - t, t, Width - 1 - t, Height - 1 - t, color, false, false);
        }
    }

    internal static void DrawPolygon(uint[] pixels, double cx, double cy, double rad, int sides, double angOffset, uint color, bool additive)
    {
        int prevX = 0, prevY = 0;
        for (var i = 0; i <= sides; i++)
        {
            var ang = angOffset + i * Math.Tau / sides;
            var x = (int)(cx + Math.Cos(ang) * rad);
            var y = (int)(cy + Math.Sin(ang) * rad);
            if (i > 0) DrawLine(pixels, prevX, prevY, x, y, color, additive, false);
            prevX = x; prevY = y;
        }
    }

    internal static void DrawLine(uint[] pixels, int x0, int y0, int x1, int y1, uint color, bool additive, bool thick)
    {
        // Preset maths can put a point billions of pixels away, which would overflow the steps below or walk them for minutes.
        x0 = Math.Clamp(x0, -MaxCoordinate, MaxCoordinate);
        y0 = Math.Clamp(y0, -MaxCoordinate, MaxCoordinate);
        x1 = Math.Clamp(x1, -MaxCoordinate, MaxCoordinate);
        y1 = Math.Clamp(y1, -MaxCoordinate, MaxCoordinate);

        var steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
        if (steps == 0) { Plot(pixels, x0, y0, color, additive); return; }
        for (var i = 0; i <= steps; i++)
        {
            var x = x0 + (x1 - x0) * i / steps;
            var y = y0 + (y1 - y0) * i / steps;
            Plot(pixels, x, y, color, additive);
            if (thick)
            {
                Plot(pixels, x + 1, y, color, additive);
                Plot(pixels, x, y + 1, color, additive);
            }
        }
    }

    internal static void Plot(uint[] pixels, int x, int y, uint color, bool additive)
    {
        if ((uint)x >= Width || (uint)y >= Height) return;
        var idx = y * Width + x;
        var dst = pixels[idx];
        var a = ((color >> 24) & 0xff) / 255f;
        var sr = (int)(((color >> 16) & 0xff) * a);
        var sg = (int)(((color >> 8) & 0xff) * a);
        var sb = (int)((color & 0xff) * a);
        var dr = (int)((dst >> 16) & 0xff);
        var dg = (int)((dst >> 8) & 0xff);
        var db = (int)(dst & 0xff);
        int r, g, b;
        if (additive)
        {
            r = Math.Min(255, dr + sr);
            g = Math.Min(255, dg + sg);
            b = Math.Min(255, db + sb);
        }
        else
        {
            var inv = 1f - a;
            r = Math.Min(255, (int)(dr * inv) + sr);
            g = Math.Min(255, (int)(dg * inv) + sg);
            b = Math.Min(255, (int)(db * inv) + sb);
        }
        pixels[idx] = 0xff000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
    }

    internal static uint ToArgb(double r, double g, double b, double a)
    {
        var aa = (uint)Math.Clamp((int)(a * 255), 0, 255);
        var rr = (uint)Math.Clamp((int)(r * 255), 0, 255);
        var gg = (uint)Math.Clamp((int)(g * 255), 0, 255);
        var bb = (uint)Math.Clamp((int)(b * 255), 0, 255);
        return (aa << 24) | (rr << 16) | (gg << 8) | bb;
    }
}
