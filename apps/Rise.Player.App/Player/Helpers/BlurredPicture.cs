using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Rise.App.Player.Helpers;

/// <summary>
/// Makes a soft copy of a cover, to lie behind a page. A cover stretched over a window shows its pixels. It is blurred once,
/// while it is small, so that showing and scrolling it costs no more than any other picture.
/// </summary>
internal static class BlurredPicture
{
    private const int LongerSide = 340;
    // Going over it three times comes close to a true blur.
    private const int Reach = 2;
    private const int Times = 3;

    internal static async Task<WriteableBitmap> LoadAsync(Uri address)
    {
        using var stream = await RandomAccessStreamReference.CreateFromUri(CoverSizes.Fit(address, LongerSide)).OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var scale = Math.Min(1, (double)LongerSide / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var width = Math.Max(1, (int)Math.Round(decoder.PixelWidth * scale));
        var height = Math.Max(1, (int)Math.Round(decoder.PixelHeight * scale));
        var small = new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height, InterpolationMode = BitmapInterpolationMode.Fant };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, small, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var pixels = data.DetachPixelData();
        await Task.Run(() =>
        {
            var other = new byte[pixels.Length];
            for (var i = 0; i < Times; i++)
            {
                BlurLines(pixels, other, lines: height, length: width, step: 4, lineStep: width * 4);
                BlurLines(other, pixels, lines: width, length: height, step: width * 4, lineStep: 4);
            }
        });
        var picture = new WriteableBitmap(width, height);
        pixels.CopyTo(picture.PixelBuffer);
        picture.Invalidate();
        return picture;
    }

    // Each pixel becomes the average of those beside it. Past an edge, the pixel at the edge counts again.
    private static void BlurLines(byte[] from, byte[] to, int lines, int length, int step, int lineStep)
    {
        const int Across = Reach * 2 + 1;
        for (var line = 0; line < lines; line++)
        {
            for (var part = 0; part < 4; part++)
            {
                var start = line * lineStep + part;
                int At(int i) => from[start + Math.Clamp(i, 0, length - 1) * step];
                var sum = 0;
                for (var i = -Reach; i <= Reach; i++) sum += At(i);
                for (var i = 0; i < length; i++)
                {
                    to[start + i * step] = (byte)((sum + Across / 2) / Across);
                    sum += At(i + Reach + 1) - At(i - Reach);
                }
            }
        }
    }
}
