using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using static Rise.Visualiser.PresetCanvas;

namespace Rise.Visualiser;

// One Winamp AVS (.avs) preset: the effects found in its binary list and the state that carries over from frame to frame.
internal sealed class AvsPreset
{
    private int frameCounter;
    private double prevBass;

    private readonly List<AvsSuperscope> scopes = new();
    private bool hasBlur;
    private bool hasBassSpin;
    private uint bassSpinColor = 0xffffffffu;
    private bool hasParticle;
    private uint particleColor = 0xffffffffu;
    private bool hasSimple;
    private uint simpleColor = 0xff38bdf8u;
    private double zoom = 1.0;
    private double rot;
    private double fade = 0.92;
    private bool additive;
    private float particleX = 0.5f, particleY = 0.5f, particleVx = 0.015f, particleVy = 0.011f;

    private sealed class AvsSuperscope
    {
        public readonly List<string> Init = new();
        public readonly List<string> Frame = new();
        public readonly List<string> Beat = new();
        public readonly List<string> Point = new();
        public readonly List<uint> Colors = new();
        public bool InitRan;
        public readonly Dictionary<string, double> ScopeVars = new(StringComparer.OrdinalIgnoreCase);
    }

    internal AvsPreset(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var offset = 0;
            // Header: "Nullsoft AVS Preset 0.2\x1a" (24 bytes) or 0.1
            if (bytes.Length >= 24 && Encoding.ASCII.GetString(bytes, 0, 19) == "Nullsoft AVS Preset")
            {
                offset = 24;
                if (offset < bytes.Length && bytes[offset] == 0x01) offset++; // optional clear-every-frame byte in some presets
            }

            ParseAvsList(bytes, offset, bytes.Length);
        }
        catch (Exception ex) { Debug.WriteLine($"AVS preset parse failed: {ex}"); }

        if (scopes.Count == 0 && !hasSimple && !hasBassSpin && !hasParticle)
            hasSimple = true;
    }

    private void ParseAvsList(byte[] bytes, int start, int end)
    {
        var pos = start;
        while (pos + 8 <= end)
        {
            var id = BitConverter.ToInt32(bytes, pos);
            pos += 4;
            if (id < 0 || id > 0x10000) break;

            if (id >= 0x4000)
            {
                if (pos + 36 > end) break;
                pos += 32; // APE name
            }

            var size = BitConverter.ToInt32(bytes, pos);
            pos += 4;
            if (size < 0 || pos + size > end) break;

            ParseAvsEffect(id, bytes, pos, size);
            pos += size;
        }
    }

    private void ParseAvsEffect(int id, byte[] bytes, int start, int size)
    {
        switch (id)
        {
            case 0: // Simple (Spectrum / Oscilloscope)
                hasSimple = true;
                if (size >= 16)
                {
                    var numColors = BitConverter.ToInt32(bytes, start + 8);
                    if (numColors > 0)
                        simpleColor = ReadAvsColor(bytes, start + 12);
                }
                break;
            case 6: // Blur
                hasBlur = true;
                break;
            case 7: // Bass Spin
                hasBassSpin = true;
                if (size >= 8) bassSpinColor = ReadAvsColor(bytes, start + 4);
                break;
            case 8: // Moving Particle
                hasParticle = true;
                if (size >= 8) particleColor = ReadAvsColor(bytes, start + 4);
                break;
            case 9: // Rotoblitter
                zoom = 1.035;
                rot = 0.025;
                break;
            case 15: // Trans / Movement
                zoom = 1.025;
                break;
            case 16: // Fadeout
                if (size >= 4)
                {
                    var speed = BitConverter.ToInt32(bytes, start);
                    fade = Math.Clamp(1.0 - speed / 255.0, 0.75, 0.96);
                }
                break;
            case 25: // Colorfade
                additive = true;
                break;
            case 36: // Superscope
                ParseSuperscope(bytes, start, size);
                break;
            case 43: // Dynamic Movement
                zoom = 1.02;
                rot = 0.015;
                break;
        }
    }

    private void ParseSuperscope(byte[] bytes, int start, int size)
    {
        try
        {
            var pos = start;
            var end = start + size;
            string ReadAvsString()
            {
                if (pos + 4 > end) return "";
                var len = BitConverter.ToInt32(bytes, pos);
                pos += 4;
                if (len <= 0 || pos + len > end) return "";
                var s = Encoding.ASCII.GetString(bytes, pos, len).TrimEnd('\0');
                pos += len;
                return s;
            }

            // AVS Superscope format: version check (first int may be 1 if new string format)
            if (pos + 4 <= end && BitConverter.ToInt32(bytes, pos) == 1) pos += 4;
            var point = ReadAvsString();
            var frame = ReadAvsString();
            var beat = ReadAvsString();
            var init = ReadAvsString();

            var scope = new AvsSuperscope();
            PresetScript.Split(new[] { init }, scope.Init);
            PresetScript.Split(new[] { frame }, scope.Frame);
            PresetScript.Split(new[] { beat }, scope.Beat);
            PresetScript.Split(new[] { point }, scope.Point);

            if (pos + 8 <= end)
            {
                pos += 4; // which_ch
                var numColors = Math.Clamp(BitConverter.ToInt32(bytes, pos), 0, 16);
                pos += 4;
                for (var c = 0; c < numColors && pos + 4 <= end; c++)
                {
                    scope.Colors.Add(ReadAvsColor(bytes, pos));
                    pos += 4;
                }
            }
            if (scope.Colors.Count == 0) scope.Colors.Add(0xff38bdf8u);
            if (scope.Point.Count > 0) scopes.Add(scope);
        }
        catch (Exception ex) { Debug.WriteLine($"AVS superscope parse failed: {ex}"); }
    }

    private static uint ReadAvsColor(byte[] bytes, int pos)
    {
        if (pos + 4 > bytes.Length) return 0xffffffffu;
        var b = bytes[pos];
        var g = bytes[pos + 1];
        var r = bytes[pos + 2];
        return 0xff000000u | ((uint)r << 16) | ((uint)g << 8) | b;
    }

    internal void Draw(uint[] pixels, uint[] feedback, float[] levels, double phase, float bass, float mid, float treb)
    {
        frameCounter++;
        var isBeat = bass > prevBass + 0.12 && bass > 0.28;
        Warp(pixels, feedback, (float)(zoom + bass * 0.025), (float)rot, 0, 0, 1, 1, 0.5f, 0.5f, (float)fade);
        if (hasBlur) Blur(pixels, feedback);

        foreach (var scope in scopes)
        {
            var sv = scope.ScopeVars;
            sv["w"] = Width; sv["h"] = Height;
            sv["b"] = isBeat ? 1.0 : 0.0;
            sv["pi"] = Math.PI;
            sv["n"] = 180.0;
            if (!scope.InitRan)
            {
                sv["red"] = 1; sv["green"] = 1; sv["blue"] = 1;
                foreach (var s in scope.Init) PresetScript.Run(sv, s);
                scope.InitRan = true;
            }
            foreach (var s in scope.Frame) PresetScript.Run(sv, s);
            if (isBeat) foreach (var s in scope.Beat) PresetScript.Run(sv, s);

            var colorIdx = (frameCounter / 20) % scope.Colors.Count;
            var baseCol = scope.Colors[colorIdx];
            var n = (int)Math.Clamp(sv.GetValueOrDefault("n", 180), 32, 360);
            int prevX = 0, prevY = 0;
            for (var i = 0; i < n; i++)
            {
                var t = (double)i / Math.Max(1, n - 1);
                var amp = SampleBand(levels, t);
                sv["i"] = t;
                sv["v"] = (amp - 0.15) * 1.4 * Math.Sin(t * Math.Tau * 3 + phase * 2);
                sv["x"] = t * 2 - 1;
                sv["y"] = sv["v"];
                foreach (var s in scope.Point) PresetScript.Run(sv, s);
                var px = (int)((sv.GetValueOrDefault("x", 0) * 0.5 + 0.5) * Width);
                var py = (int)((sv.GetValueOrDefault("y", 0) * 0.5 + 0.5) * Height);
                var col = baseCol;
                if (sv.ContainsKey("red") || sv.ContainsKey("green") || sv.ContainsKey("blue"))
                    col = ToArgb(sv.GetValueOrDefault("red", 1), sv.GetValueOrDefault("green", 1), sv.GetValueOrDefault("blue", 1), 1.0);
                if (i > 0) DrawLine(pixels, prevX, prevY, px, py, col, additive, false);
                else Plot(pixels, px, py, col, additive);
                prevX = px; prevY = py;
            }
        }

        if (hasBassSpin)
        {
            var spin = phase * 2.5 + bass * 2.0;
            var r = 45 + bass * 90;
            var x0 = (int)(Width / 2.0 + Math.Cos(spin) * r);
            var y0 = (int)(Height / 2.0 + Math.Sin(spin) * r);
            var x1 = (int)(Width / 2.0 - Math.Cos(spin) * r);
            var y1 = (int)(Height / 2.0 - Math.Sin(spin) * r);
            DrawLine(pixels, x0, y0, x1, y1, bassSpinColor, true, true);
        }

        if (hasParticle)
        {
            particleX += particleVx * (1 + bass * 3);
            particleY += particleVy * (1 + mid * 3);
            if (particleX is < 0.05f or > 0.95f) particleVx = -particleVx;
            if (particleY is < 0.05f or > 0.95f) particleVy = -particleVy;
            DrawPolygon(pixels, particleX * Width, particleY * Height, 6 + treb * 16, 8, phase, particleColor, true);
        }

        if (hasSimple && scopes.Count == 0)
        {
            var prevX = 0; var prevY = Height / 2;
            for (var i = 0; i <= 128; i++)
            {
                var t = (double)i / 128;
                var amp = SampleBand(levels, t);
                var x = (int)(t * (Width - 20) + 10);
                var y = (int)(Height * 0.5 + Math.Sin(t * Math.Tau * 4 + phase * 3) * (15 + amp * 130));
                if (i > 0) DrawLine(pixels, prevX, prevY, x, y, simpleColor, additive, true);
                prevX = x; prevY = y;
            }
        }

        prevBass = bass;
    }
}
