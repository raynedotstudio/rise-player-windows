using System;
using System.IO;
using System.Threading.Tasks;
using Rise.Library.Native;
using Windows.Graphics.Imaging;

namespace Rise.App.Player;

// Recolors a monochrome artist logo that would blend into the current theme:
// a white logo becomes black on light theme, and a black logo becomes white on dark theme.
// Colored logos and logos that already contrast with the theme are returned unchanged.
internal static class ArtistLogoTint
{
    public static async Task<Uri> ForThemeAsync(Uri logo, bool lightTheme)
    {
        try
        {
            var sourcePath = logo.LocalPath;
            var variantPath = sourcePath + (lightTheme ? ".black.png" : ".white.png");
            if (File.Exists(variantPath)) return new Uri(variantPath);

            using var input = File.OpenRead(sourcePath).AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input);
            var data = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            var pixels = data.DetachPixelData();

            if (!RiseImaging.RecolourLogo(pixels, lightTheme)) return logo;

            var tempPath = variantPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var output = File.Create(tempPath).AsRandomAccessStream())
            {
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, decoder.PixelWidth, decoder.PixelHeight, decoder.DpiX, decoder.DpiY, pixels);
                await encoder.FlushAsync();
            }

            File.Move(tempPath, variantPath, overwrite: true);
            return new Uri(variantPath);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return logo;
        }
    }
}
