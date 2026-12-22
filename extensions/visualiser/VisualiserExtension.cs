using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Rise.Player.Extensions;

#if !RISE_BUILTIN_EXTENSION
[assembly: RiseExtension(typeof(Rise.Visualiser.VisualiserExtension))]
#endif

namespace Rise.Visualiser;

internal sealed record VisualiserOutputSize(
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height);

internal sealed record VisualiserMenuInfo(
    [property: JsonPropertyName("presetName")] string? PresetName,
    [property: JsonPropertyName("presetExtension")] string? PresetExtension);

internal sealed record VisualiserExtensionsFilter(
    [property: JsonPropertyName("extensions")] string[] Extensions);

internal sealed record VisualiserPathPayload(
    [property: JsonPropertyName("path")] string Path);

[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(VisualiserOutputSize))]
[JsonSerializable(typeof(VisualiserMenuInfo))]
[JsonSerializable(typeof(VisualiserExtensionsFilter))]
[JsonSerializable(typeof(VisualiserPathPayload))]
internal sealed partial class VisualiserJsonContext : JsonSerializerContext
{
}

// Visualiser requests. Frame pixels never go through JSON: the host passes the addresses of its pinned
// frame buffers, and the extension reads and writes them directly.
public sealed class VisualiserExtension : IRiseExtension
{
    private readonly ClassicVisualiser classic = new();
    private CustomPresetStore presets = null!;
    private int paletteRequest;

    public void Initialize(IExtensionHost host)
    {
        presets = new CustomPresetStore(host.DataFolder);

        host.Handle("visualiser.usesFrequencyData", payload =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(ClassicVisualiser.UsesFrequencyData(ReadString(payload, "effectId")), VisualiserJsonContext.Default.Boolean)));

        host.Handle("visualiser.outputSize", _ =>
            Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new VisualiserOutputSize(ClassicVisualiser.Width, ClassicVisualiser.Height), VisualiserJsonContext.Default.VisualiserOutputSize)));

        host.Handle("visualiser.draw", payload =>
        {
            var output = ClassicVisualiser.UsesFrequencyData(ReadString(payload, "effectId"))
                ? DrawFromHostBuffers(payload)
                : ReadOnlySpan<byte>.Empty;
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(output.Length, VisualiserJsonContext.Default.Int32));
        });

        host.Handle("visualiser.setTransparentBackground", payload =>
            SetAndReturnNull(() => classic.TransparentBackground = ReadBool(payload, "transparent")));

        host.Handle("visualiser.setUseAlbumArtColours", payload =>
            SetAndReturnNull(() => classic.UseAlbumArtColors = ReadBool(payload, "useAlbumArtColors")));

        host.Handle("visualiser.setPalette", payload =>
            SetAndReturnNull(() => SetPalette(ReadPalette(payload))));

        host.Handle("visualiser.setPaletteFromSource", payload =>
            SetAndReturnNull(() => SetPalette(VisualiserPalette.BuildFromSource(ReadString(payload, "source"), ReadStrings(payload, "customColours")))));

        host.Handle("visualiser.setPaletteFromAlbumArt", async payload =>
        {
            // Decoding is slower for large covers, so a skipped track's palette can arrive after the next track's. Only the latest request counts.
            var request = Interlocked.Increment(ref paletteRequest);
            var palette = await VisualiserPalette.ExtractFromAlbumArtAsync(ReadBytes(payload, "albumArt"));
            if (request == Volatile.Read(ref paletteRequest)) classic.AlbumArtPalette = palette;
            return null;
        });

        host.Handle("visualiser.setCustomPreset", payload =>
            SetAndReturnNull(() => classic.SetCustomPreset(ReadNullableString(payload, "path"))));

        // Menu descriptor for the player's Visuals submenu. The player builds the items from this.
        host.Handle("visualiser.menu", _ =>
        {
            var active = presets.ActivePath;
            return Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new VisualiserMenuInfo(
                active == null ? null : Path.GetFileNameWithoutExtension(active),
                active == null ? null : Path.GetExtension(active).ToLowerInvariant()), VisualiserJsonContext.Default.VisualiserMenuInfo));
        });

        // Asks the player to pick a Milkdrop (.milk) or AVS (.avs) preset, imports it, and returns the new preset descriptor (or null if cancelled).
        host.Handle("visualiser.addPreset", async _ =>
        {
            var picked = await host.Request("host.pickFilePath", JsonSerializer.SerializeToElement(new VisualiserExtensionsFilter([".milk", ".avs"]), VisualiserJsonContext.Default.VisualiserExtensionsFilter));
            if (picked is not { ValueKind: JsonValueKind.String } source) return null;
            var stored = presets.Import(source.GetString() ?? "");
            if (stored == null) return null;
            classic.SetImportedPreset(stored);
            return JsonSerializer.SerializeToElement(new VisualiserPathPayload(stored), VisualiserJsonContext.Default.VisualiserPathPayload);
        });

        // Applies the stored preset to the renderer. Returns the stored path, or null if there is none.
        host.Handle("visualiser.selectPreset", _ =>
        {
            var active = presets.ActivePath;
            classic.SetCustomPreset(active);
            return Task.FromResult<JsonElement?>(active == null ? null : JsonSerializer.SerializeToElement(new VisualiserPathPayload(active), VisualiserJsonContext.Default.VisualiserPathPayload));
        });
    }

    // Sets a palette that is ready now, and drops any album-art palette still being extracted.
    private void SetPalette((byte R, byte G, byte B)[]? palette)
    {
        Interlocked.Increment(ref paletteRequest);
        classic.AlbumArtPalette = palette;
    }

    // Reads the host's pinned frequency buffer and writes the rendered frame into its pinned output buffer.
    private ReadOnlySpan<byte> DrawFromHostBuffers(JsonElement? payload)
    {
        var frequency = HostBuffer(ReadLong(payload, "frequencyAddress"), ReadInt(payload, "frequencyLength"));
        var rendered = classic.Draw(ReadString(payload, "effectId"), frequency, ReadInt(payload, "width"), ReadInt(payload, "height"), ReadInt(payload, "stride"));
        rendered.CopyTo(HostBuffer(ReadLong(payload, "outputAddress"), ReadInt(payload, "outputLength")));
        return rendered;
    }

    // The host owns the buffer and keeps it pinned for the lifetime of the render loop.
    private static Span<byte> HostBuffer(long address, int length)
    {
        if (length <= 0) return Span<byte>.Empty;
        unsafe
        {
            return new Span<byte>((void*)address, length);
        }
    }

    private static Task<JsonElement?> SetAndReturnNull(Action action)
    {
        action();
        return Task.FromResult<JsonElement?>(null);
    }

    private static string ReadString(JsonElement? payload, string name) =>
        ReadNullableString(payload, name) ?? "";

    private static string? ReadNullableString(JsonElement? payload, string name) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int ReadInt(JsonElement? payload, string name) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) ? value.GetInt32() : 0;

    private static long ReadLong(JsonElement? payload, string name) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) ? value.GetInt64() : 0;

    private static bool ReadBool(JsonElement? payload, string name) =>
        payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) && value.GetBoolean();

    private static IReadOnlyList<string> ReadStrings(JsonElement? payload, string name)
    {
        var list = new List<string>();
        if (payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array)
            foreach (var item in array.EnumerateArray()) list.Add(item.GetString() ?? "");
        return list;
    }

    private static byte[]? ReadBytes(JsonElement? payload, string name)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } p || !p.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        return Convert.FromBase64String(value.GetString() ?? "");
    }

    private static (byte R, byte G, byte B)[]? ReadPalette(JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } p || !p.TryGetProperty("palette", out var array) || array.ValueKind != JsonValueKind.Array) return null;
        var result = new List<(byte R, byte G, byte B)>();
        foreach (var item in array.EnumerateArray())
            result.Add(((byte)item.GetProperty("r").GetInt32(), (byte)item.GetProperty("g").GetInt32(), (byte)item.GetProperty("b").GetInt32()));
        return result.ToArray();
    }
}
