using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI.ViewManagement;

namespace Rise.Visualiser;

/// <summary>Finds the colours the effects are drawn in. An empty palette leaves the effect its own.</summary>
internal sealed class VisualiserPalette(VisualiserCore core)
{
    // The cover is made this small first, as only its main colours matter.
    private const int SampleSize = 16;

    internal async Task<uint[]> FromSourceAsync(string source, IReadOnlyList<string> customColours) => source switch
    {
        "SystemAccent" when Accent() is { } accent => await core.PaletteOfAccentAsync(accent).ConfigureAwait(false),
        "Custom" => await core.PaletteOfTextAsync(customColours).ConfigureAwait(false),
        _ => [],
    };

    internal async Task<uint[]> FromCoverAsync(byte[]? cover)
    {
        if (cover is not { Length: > 0 }) return [];
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(cover);
                await writer.StoreAsync().AsTask().ConfigureAwait(false);
            }
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask().ConfigureAwait(false);
            var pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform { ScaledWidth = SampleSize, ScaledHeight = SampleSize },
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);
            return await core.PaletteOfPictureAsync(pixels.DetachPixelData(), SampleSize, SampleSize).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Covers come from arbitrary files and the decoder reports bad ones with many WinRT errors. No palette is a normal result.
            Debug.WriteLine($"Visualiser album-art palette failed: {ex.Message}");
            return [];
        }
    }

    private static uint? Accent()
    {
        try
        {
            var accent = new UISettings().GetColorValue(UIColorType.Accent);
            return (uint)(accent.R << 16 | accent.G << 8 | accent.B);
        }
        catch (Exception ex)
        {
            // UISettings can fail with several WinRT errors. The effect's own colours are used instead.
            Debug.WriteLine($"Visualiser accent colour unavailable: {ex.Message}");
            return null;
        }
    }
}
