using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using static Rise.Visualiser.PresetCanvas;

namespace Rise.Visualiser;

// One MilkDrop (.milk) preset: its parsed values and the state that carries over from frame to frame.
internal sealed class MilkPreset
{
    private readonly Dictionary<string, double> vars = new(StringComparer.OrdinalIgnoreCase);
    private int frameCounter;

    private double decay = 0.96;
    private double baseZoom = 1.01;
    private double baseRot;
    private double baseDx;
    private double baseDy;
    private double baseSx = 1.0;
    private double baseSy = 1.0;
    private double baseCx = 0.5;
    private double baseCy = 0.5;
    private double waveR = 0.5;
    private double waveG = 0.8;
    private double waveB = 1.0;
    private double waveA = 0.9;
    private double waveX = 0.5;
    private double waveY = 0.5;
    private int waveMode;
    private double waveScale = 1.0;
    private bool waveDots;
    private bool waveThick;
    private bool waveAdditive;
    private double obR, obG, obB, obA, obSize;
    private double ibR, ibG, ibB, ibA, ibSize;
    private readonly List<string> perFrameInit = new();
    private readonly List<string> perFrameStatements = new();
    private readonly MilkCustomShape[] customShapes = { new(), new(), new(), new() };
    private readonly MilkCustomWave[] customWaves = { new(), new(), new(), new() };

    private sealed class MilkCustomShape
    {
        public bool Enabled;
        public int Sides = 4;
        public bool Additive;
        public double X = 0.5, Y = 0.5, Rad = 0.1, Ang;
        public double R = 1, G = 1, B = 1, A = 1;
        public double R2, G2, B2, A2;
        public readonly List<string> PerFrame = new();
    }

    private sealed class MilkCustomWave
    {
        public bool Enabled;
        public int Samples = 128;
        public bool Additive;
        public bool DrawDots;
        public bool Thick;
        public double Scaling = 1.0;
        public double R = 1, G = 1, B = 1, A = 1;
        public readonly List<string> PerFrame = new();
        public readonly List<string> PerPoint = new();
    }

    // A null path gives the default look. A preset that fails to parse keeps the values read before the failure.
    internal MilkPreset(string? path)
    {
        if (path != null) Load(path);
    }

    private void Load(string path)
    {
        try
        {
            var initLines = new SortedDictionary<int, string>();
            var perFrameLines = new SortedDictionary<int, string>();
            var shapeFrames = new SortedDictionary<int, string>[4];
            var waveFrames = new SortedDictionary<int, string>[4];
            var wavePoints = new SortedDictionary<int, string>[4];
            for (var i = 0; i < 4; i++)
            {
                shapeFrames[i] = new SortedDictionary<int, string>();
                waveFrames[i] = new SortedDictionary<int, string>();
                wavePoints[i] = new SortedDictionary<int, string>();
            }

            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('[') || line.StartsWith("//")) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var key = line[..eq].Trim();
                var val = line[(eq + 1)..].Trim();

                if (TryIndexedKey(key, "per_frame_init_", out var idx)) { initLines[idx] = val; continue; }
                if (TryIndexedKey(key, "per_frame_", out idx)) { perFrameLines[idx] = val; continue; }

                if (key.StartsWith("shape_", StringComparison.OrdinalIgnoreCase) && key.Length > 8 && key[6] is >= '0' and <= '3')
                {
                    var sIdx = key[6] - '0';
                    var rest = key[7..];
                    if (TryIndexedKey(rest, "_per_frame", out var ln)) { shapeFrames[sIdx][ln] = val; continue; }
                }

                if (key.StartsWith("wave_", StringComparison.OrdinalIgnoreCase) && key.Length > 7 && key[5] is >= '0' and <= '3')
                {
                    var wIdx = key[5] - '0';
                    var rest = key[6..];
                    if (TryIndexedKey(rest, "_per_frame", out var ln)) { waveFrames[wIdx][ln] = val; continue; }
                    if (TryIndexedKey(rest, "_per_point", out ln)) { wavePoints[wIdx][ln] = val; continue; }
                }

                if (!double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var num)) continue;

                if (key.StartsWith("shapecode_", StringComparison.OrdinalIgnoreCase) && key.Length > 12 && key[10] is >= '0' and <= '3')
                {
                    var s = customShapes[key[10] - '0'];
                    switch (key[12..].ToLowerInvariant())
                    {
                        case "enabled": s.Enabled = num > 0.5; break;
                        case "sides": s.Sides = Math.Clamp((int)num, 3, 64); break;
                        case "additive": s.Additive = num > 0.5; break;
                        case "x": s.X = num; break;
                        case "y": s.Y = num; break;
                        case "rad": s.Rad = num; break;
                        case "ang": s.Ang = num; break;
                        case "r": s.R = num; break;
                        case "g": s.G = num; break;
                        case "b": s.B = num; break;
                        case "a": s.A = num; break;
                        case "r2": s.R2 = num; break;
                        case "g2": s.G2 = num; break;
                        case "b2": s.B2 = num; break;
                        case "a2": s.A2 = num; break;
                    }
                    continue;
                }

                if (key.StartsWith("wavecode_", StringComparison.OrdinalIgnoreCase) && key.Length > 11 && key[9] is >= '0' and <= '3')
                {
                    var w = customWaves[key[9] - '0'];
                    switch (key[11..].ToLowerInvariant())
                    {
                        case "enabled": w.Enabled = num > 0.5; break;
                        case "samples": w.Samples = Math.Clamp((int)num, 16, 512); break;
                        case "bdrawdots": w.DrawDots = num > 0.5; break;
                        case "badditive": w.Additive = num > 0.5; break;
                        case "busedots": w.DrawDots = num > 0.5; break;
                        case "thick": w.Thick = num > 0.5; break;
                        case "scaling": w.Scaling = num; break;
                        case "r": w.R = num; break;
                        case "g": w.G = num; break;
                        case "b": w.B = num; break;
                        case "a": w.A = num; break;
                    }
                    continue;
                }

                switch (key.ToLowerInvariant())
                {
                    case "fdecay": decay = Math.Clamp(num, 0.50, 0.996); break;
                    case "zoom": baseZoom = Math.Clamp(num, 0.85, 1.18); break;
                    case "rot": baseRot = Math.Clamp(num, -0.5, 0.5); break;
                    case "dx": baseDx = num; break;
                    case "dy": baseDy = num; break;
                    case "sx": baseSx = num; break;
                    case "sy": baseSy = num; break;
                    case "cx": baseCx = num; break;
                    case "cy": baseCy = num; break;
                    case "wave_r": waveR = Math.Clamp(num, 0, 1); break;
                    case "wave_g": waveG = Math.Clamp(num, 0, 1); break;
                    case "wave_b": waveB = Math.Clamp(num, 0, 1); break;
                    case "wave_a": waveA = Math.Clamp(num, 0, 1); break;
                    case "wave_x": waveX = num; break;
                    case "wave_y": waveY = num; break;
                    case "nwavemode":
                    case "wave_mode": waveMode = (int)num; break;
                    case "fwavescale": waveScale = Math.Clamp(num, 0.1, 4.0); break;
                    case "bwavedots": waveDots = num > 0.5; break;
                    case "bwavethick": waveThick = num > 0.5; break;
                    case "badditivewaves": waveAdditive = num > 0.5; break;
                    case "ob_r": obR = num; break;
                    case "ob_g": obG = num; break;
                    case "ob_b": obB = num; break;
                    case "ob_a": obA = num; break;
                    case "ob_size": obSize = num; break;
                    case "ib_r": ibR = num; break;
                    case "ib_g": ibG = num; break;
                    case "ib_b": ibB = num; break;
                    case "ib_a": ibA = num; break;
                    case "ib_size": ibSize = num; break;
                }
            }

            PresetScript.Split(initLines.Values, perFrameInit);
            PresetScript.Split(perFrameLines.Values, perFrameStatements);
            for (var i = 0; i < 4; i++)
            {
                PresetScript.Split(shapeFrames[i].Values, customShapes[i].PerFrame);
                PresetScript.Split(waveFrames[i].Values, customWaves[i].PerFrame);
                PresetScript.Split(wavePoints[i].Values, customWaves[i].PerPoint);
            }
        }
        catch (Exception ex) { Debug.WriteLine($"MilkDrop preset parse failed: {ex}"); }
    }

    private static bool TryIndexedKey(string key, string prefix, out int index)
    {
        index = 0;
        if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = key[prefix.Length..];
        if (suffix.Length == 0) return true;
        return int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out index);
    }

    internal void Draw(uint[] pixels, uint[] feedback, float[] levels, double phase, float bass, float mid, float treb)
    {
        frameCounter++;
        vars["bass"] = bass * 2.4;
        vars["mid"] = mid * 2.4;
        vars["treb"] = treb * 2.4;
        vars["bass_att"] = bass * 2.1;
        vars["mid_att"] = mid * 2.1;
        vars["treb_att"] = treb * 2.1;
        vars["time"] = phase * 2.0;
        vars["frame"] = frameCounter;
        vars["fps"] = 30.0;
        vars["progress"] = (frameCounter % 900) / 900.0;
        vars["pi"] = Math.PI;
        vars["e"] = Math.E;

        vars["zoom"] = baseZoom;
        vars["rot"] = baseRot;
        vars["dx"] = baseDx;
        vars["dy"] = baseDy;
        vars["sx"] = baseSx;
        vars["sy"] = baseSy;
        vars["cx"] = baseCx;
        vars["cy"] = baseCy;
        vars["wave_r"] = waveR;
        vars["wave_g"] = waveG;
        vars["wave_b"] = waveB;
        vars["wave_a"] = waveA;
        vars["wave_x"] = waveX;
        vars["wave_y"] = waveY;
        vars["decay"] = decay;

        if (frameCounter == 1)
        {
            foreach (var s in perFrameInit) PresetScript.Run(vars, s);
        }

        foreach (var stmt in perFrameStatements)
            PresetScript.Run(vars, stmt);

        var zoom = (float)Math.Clamp(vars.GetValueOrDefault("zoom", baseZoom), 0.85, 1.18);
        var rot = (float)Math.Clamp(vars.GetValueOrDefault("rot", baseRot), -0.35, 0.35);
        var dx = (float)Math.Clamp(vars.GetValueOrDefault("dx", baseDx), -0.1, 0.1);
        var dy = (float)Math.Clamp(vars.GetValueOrDefault("dy", baseDy), -0.1, 0.1);
        var sx = (float)Math.Clamp(vars.GetValueOrDefault("sx", baseSx), 0.85, 1.15);
        var sy = (float)Math.Clamp(vars.GetValueOrDefault("sy", baseSy), 0.85, 1.15);
        var cx = (float)Math.Clamp(vars.GetValueOrDefault("cx", baseCx), 0.0, 1.0);
        var cy = (float)Math.Clamp(vars.GetValueOrDefault("cy", baseCy), 0.0, 1.0);
        var fade = (float)Math.Clamp(vars.GetValueOrDefault("decay", decay), 0.55, 0.992);

        Warp(pixels, feedback, zoom, rot, dx, dy, sx, sy, cx, cy, fade);

        // Outer & inner borders
        if (obA > 0.02 && obSize > 0.001)
            DrawBorder(pixels, obSize, ToArgb(obR, obG, obB, obA));
        if (ibA > 0.02 && ibSize > 0.001)
            DrawBorder(pixels, ibSize, ToArgb(ibR, ibG, ibB, ibA));

        // Main MilkDrop waveform
        var wa = vars.GetValueOrDefault("wave_a", waveA);
        if (wa > 0.02)
        {
            var color = ToArgb(vars.GetValueOrDefault("wave_r", waveR), vars.GetValueOrDefault("wave_g", waveG), vars.GetValueOrDefault("wave_b", waveB), wa);
            var wcx = vars.GetValueOrDefault("wave_x", waveX) * Width;
            var wcy = (1.0 - vars.GetValueOrDefault("wave_y", waveY)) * Height;
            DrawMilkWave(pixels, levels, phase, bass, wcx, wcy, color);
        }

        // Custom shapes
        foreach (var shape in customShapes)
        {
            if (!shape.Enabled) continue;
            vars["x"] = shape.X; vars["y"] = shape.Y; vars["rad"] = shape.Rad; vars["ang"] = shape.Ang;
            vars["r"] = shape.R; vars["g"] = shape.G; vars["b"] = shape.B; vars["a"] = shape.A;
            vars["r2"] = shape.R2; vars["g2"] = shape.G2; vars["b2"] = shape.B2; vars["a2"] = shape.A2;
            foreach (var stmt in shape.PerFrame) PresetScript.Run(vars, stmt);
            var sxPos = vars.GetValueOrDefault("x", shape.X) * Width;
            var syPos = (1.0 - vars.GetValueOrDefault("y", shape.Y)) * Height;
            var sRad = Math.Clamp(vars.GetValueOrDefault("rad", shape.Rad), 0.01, 0.9) * Height * 0.5;
            var sAng = vars.GetValueOrDefault("ang", shape.Ang);
            var sc = ToArgb(vars.GetValueOrDefault("r", shape.R), vars.GetValueOrDefault("g", shape.G), vars.GetValueOrDefault("b", shape.B), Math.Max(0.25, vars.GetValueOrDefault("a", shape.A)));
            DrawPolygon(pixels, sxPos, syPos, sRad, shape.Sides, sAng, sc, shape.Additive);
        }

        // Custom waves
        foreach (var cw in customWaves)
        {
            if (!cw.Enabled) continue;
            vars["r"] = cw.R; vars["g"] = cw.G; vars["b"] = cw.B; vars["a"] = cw.A;
            foreach (var stmt in cw.PerFrame) PresetScript.Run(vars, stmt);
            var prevPx = 0; var prevPy = 0;
            for (var i = 0; i < cw.Samples; i++)
            {
                var t = (double)i / Math.Max(1, cw.Samples - 1);
                var amp = SampleBand(levels, t);
                vars["sample"] = t;
                vars["value1"] = amp * cw.Scaling * Math.Sin(t * Math.Tau * 2 + phase * 2);
                vars["value2"] = amp * cw.Scaling * Math.Cos(t * Math.Tau * 2 + phase * 2);
                vars["x"] = t;
                vars["y"] = 0.5 + vars["value1"] * 0.25;
                foreach (var stmt in cw.PerPoint) PresetScript.Run(vars, stmt);
                var px = (int)(vars.GetValueOrDefault("x", t) * Width);
                var py = (int)((1.0 - vars.GetValueOrDefault("y", 0.5)) * Height);
                var cc = ToArgb(vars.GetValueOrDefault("r", cw.R), vars.GetValueOrDefault("g", cw.G), vars.GetValueOrDefault("b", cw.B), Math.Max(0.25, vars.GetValueOrDefault("a", cw.A)));
                if (cw.DrawDots) Plot(pixels, px, py, cc, cw.Additive);
                else if (i > 0) DrawLine(pixels, prevPx, prevPy, px, py, cc, cw.Additive, cw.Thick);
                prevPx = px; prevPy = py;
            }
        }
    }

    private void DrawMilkWave(uint[] pixels, float[] levels, double phase, float bass, double cx, double cy, uint color)
    {
        const int count = 160;
        int prevX = 0, prevY = 0;
        for (var i = 0; i <= count; i++)
        {
            var t = (double)i / count;
            var amp = SampleBand(levels, t);
            int x, y;
            switch (waveMode % 8)
            {
                case 0: // Circular ring
                {
                    var ang = t * Math.Tau;
                    var r = (55 + amp * 110 * waveScale + bass * 25) * (1.0 + 0.08 * Math.Sin(ang * 4 + phase));
                    x = (int)(cx + Math.Cos(ang) * r);
                    y = (int)(cy + Math.Sin(ang) * r);
                    break;
                }
                case 1: // Spiral / XY Lissajous
                {
                    var ang = t * Math.Tau * 2 + phase * 1.4;
                    var r = 20 + t * 130 * waveScale + amp * 60;
                    x = (int)(cx + Math.Cos(ang) * r);
                    y = (int)(cy + Math.Sin(ang) * r);
                    break;
                }
                case 2: // Centered horizontal spectrum
                    x = (int)(t * (Width - 40) + 20);
                    y = (int)(cy + Math.Sin(t * Math.Tau * 6 + phase * 3.0) * (10 + amp * 135 * waveScale));
                    break;
                default: // Multi-lobe polar
                {
                    var ang = t * Math.Tau + phase * 0.4;
                    var r = 45 + amp * 120 * waveScale + Math.Cos(ang * 3 - phase) * 28;
                    x = (int)(cx + Math.Cos(ang) * r);
                    y = (int)(cy + Math.Sin(ang) * r);
                    break;
                }
            }

            if (waveDots) Plot(pixels, x, y, color, waveAdditive);
            else if (i > 0) DrawLine(pixels, prevX, prevY, x, y, color, waveAdditive, waveThick);
            prevX = x; prevY = y;
        }
    }
}
