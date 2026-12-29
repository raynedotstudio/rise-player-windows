using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Rise.App.Player;

// Pushes the palette for the current track to the loaded visualiser. The album-art source reads the art asynchronously.
internal static class VisualiserPalette
{
    // As large as the extension makes the cover before it looks for colours.
    private const uint SampleSize = 16;
    private static int latest;

    internal static void Apply(byte[]? albumArt)
    {
        if (!FrameRendererFacade.IsAvailable) return;
        var request = Interlocked.Increment(ref latest);
        var source = PlayerSettingsStore.Instance.VisualiserColourSource;
        if (source != "AlbumArt")
        {
            FrameRendererFacade.SetPaletteFromSource(source, PlayerSettingsStore.Instance.CustomVisualiserColours);
            return;
        }
        _ = Task.Run(async () =>
        {
            var small = await ShrinkAsync(albumArt);
            // A skipped song's cover can be ready after the next one's.
            if (request == Volatile.Read(ref latest)) await FrameRendererFacade.SetPaletteFromAlbumArtAsync(small);
        });
    }

    // Requests to extensions are JSON, so the cover is sent as text. A whole one makes megabytes of it for each song, which
    // .NET is slow to give back.
    private static async Task<byte[]?> ShrinkAsync(byte[]? cover)
    {
        if (cover is not { Length: > 0 }) return null;
        try
        {
            using var input = new MemoryStream(cover, writable: false).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input);
            var pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform { ScaledWidth = SampleSize, ScaledHeight = SampleSize },
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, SampleSize, SampleSize, 96, 96, pixels.DetachPixelData());
            await encoder.FlushAsync();
            var small = new byte[output.Size];
            using var reader = new DataReader(output.GetInputStreamAt(0));
            await reader.LoadAsync((uint)small.Length);
            reader.ReadBytes(small);
            return small;
        }
        catch (Exception ex)
        {
            // Covers come from arbitrary files and the decoder reports bad ones with many WinRT errors. No palette is a normal result.
            System.Diagnostics.Debug.WriteLine($"Visualiser cover could not be read: {ex.Message}");
            return null;
        }
    }
}
