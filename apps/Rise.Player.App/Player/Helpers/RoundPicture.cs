using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Rise.App.Player.Helpers;

/// <summary>Makes a round picture, for places that take an image and nothing around it.</summary>
internal static class RoundPicture
{
    /// <param name="size">How wide and high it is, in pixels.</param>
    internal static async Task<WriteableBitmap> LoadAsync(Uri address, int size)
    {
        using var stream = await RandomAccessStreamReference.CreateFromUri(address).OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        // The middle of it, as wide as it is high.
        var scale = (double)size / Math.Min(decoder.PixelWidth, decoder.PixelHeight);
        var width = Math.Max((uint)size, (uint)Math.Round(decoder.PixelWidth * scale));
        var height = Math.Max((uint)size, (uint)Math.Round(decoder.PixelHeight * scale));
        var middle = new BitmapTransform
        {
            ScaledWidth = width,
            ScaledHeight = height,
            InterpolationMode = BitmapInterpolationMode.Fant,
            Bounds = new BitmapBounds { X = (width - (uint)size) / 2, Y = (height - (uint)size) / 2, Width = (uint)size, Height = (uint)size },
        };
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, middle, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var pixels = data.DetachPixelData();

        var radius = size / 2.0;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                // A pixel on the edge is partly there, which keeps the edge smooth.
                var inside = Math.Clamp(radius - Math.Sqrt(Math.Pow(x + 0.5 - radius, 2) + Math.Pow(y + 0.5 - radius, 2)) + 0.5, 0, 1);
                if (inside == 1) continue;
                for (var part = 0; part < 4; part++)
                {
                    var at = (y * size + x) * 4 + part;
                    pixels[at] = (byte)(pixels[at] * inside);
                }
            }
        }
        var picture = new WriteableBitmap(size, size);
        pixels.CopyTo(picture.PixelBuffer);
        picture.Invalidate();
        return picture;
    }
}
