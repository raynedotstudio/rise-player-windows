using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace Rise.App.Player;

// Decodes artwork and asks the shared core which colours go with it (see ArtworkColours).
internal static class ArtistArtColor
{
    private const uint SampleSize = 64;

    // Light theme gets a pale tint of the colour with black text; dark theme gets a deep shade with white text.
    public static (Color Background, Color Text) ForTheme(Color source, bool lightTheme)
    {
        var colours = ArtworkColours.ForPage(ToRgb(source), lightTheme);
        return (FromRgb(colours.Background), FromRgb(colours.Text));
    }

    /// <summary>
    /// What to tint a window with for the song playing: the shade a page would have, which the theme's text can be read
    /// on. Null when there is no colour, or the user has turned the window's tint off.
    /// </summary>
    public static Color? WindowTint(Color? artwork, ElementTheme theme) =>
        artwork is { } colour && PlayerSettingsStore.Instance.WindowGlazeEnabled ? ForTheme(colour, theme == ElementTheme.Light).Background : null;

    // Whether the artwork reads as light or dark.
    public static bool IsLight(Color color) => ArtworkColours.IsLight(ToRgb(color));

    // Light tint in light mode (dark text), dark tint in dark mode (light text).
    public static Color BackgroundTint(Color? source, bool lightTheme) =>
        FromRgb(ArtworkColours.BarTint(source is { } color ? ToRgb(color) : null, lightTheme));

    internal static int ToRgb(Color color) => color.R << 16 | color.G << 8 | color.B;

    internal static Color FromRgb(int rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static async Task<Color> DominantAsync(byte[] bytes)
    {
        var fallback = Color.FromArgb(255, 32, 32, 32);
        if (bytes.Length == 0) return fallback;
        return await DominantFromStreamAsync(new MemoryStream(bytes), clampBrightness: true, fallback).ConfigureAwait(false) ?? fallback;
    }

    public static Task<Color?> VibrantAccentAsync(byte[] bytes)
    {
        if (bytes.Length == 0) return Task.FromResult<Color?>(null);
        // The accent, the bar and the player each ask for the playing song's colour, so its picture is only read once.
        lock (LastAccentLock)
        {
            if (lastAccent.Of?.TryGetTarget(out var last) == true && ReferenceEquals(last, bytes) && lastAccent.Colour is { IsFaulted: false } known) return known;
            var colour = DominantFromStreamAsync(new MemoryStream(bytes), clampBrightness: false, fallback: null);
            lastAccent = (new WeakReference<byte[]>(bytes), colour);
            return colour;
        }
    }

    private static readonly System.Threading.Lock LastAccentLock = new();
    private static (WeakReference<byte[]>? Of, Task<Color?>? Colour) lastAccent;

    public static Task<Color?> VibrantAccentAsync(Uri image) =>
        LoadUriAndSampleAsync(image, clampBrightness: false, fallback: null);

    // Shared media colour extraction used by HubMediaBar and AccentColourService so adaptive/album-art
    // accent colours match the media bar's tint source everywhere in the app.
    public static async Task<(Color? Color, Uri? ArtworkUri)> ExtractMediaAccentAsync(
        MediaProperties? properties,
        bool cacheVideoThumbnails,
        bool cacheAlbumArt)
    {
        if (properties is null) return (null, null);
        if (properties.IsVideo)
        {
            var uri = await VideoThumbnailArtwork.LoadAsync(properties.Path, cacheVideoThumbnails).ConfigureAwait(false);
            return (uri is not null ? await VibrantAccentAsync(uri).ConfigureAwait(false) : null, uri);
        }
        if (properties.AlbumArt is { Length: > 0 } albumArt)
        {
            return (await VibrantAccentAsync(albumArt).ConfigureAwait(false), null);
        }
        if (!string.IsNullOrWhiteSpace(properties.Path))
        {
            var uri = await AlbumCardArtwork.LoadForPathAsync(properties.Path, cacheAlbumArt).ConfigureAwait(false);
            return (uri is not null ? await VibrantAccentAsync(uri).ConfigureAwait(false) : null, uri);
        }
        return (null, null);
    }

    // Uses CommunityToolkit Labs ColorPaletteSampler + AccentColorPaletteSelector on a live UIElement.
    public static async Task<Color?> SampleVibrantAccentAsync(UIElement source)
    {
        try
        {
            var sampler = new ColorPaletteSampler { Source = source };
            var selector = new AccentColorPaletteSelector();
            sampler.PaletteSelectors.Add(selector);
            await sampler.UpdatePaletteAsync();
            return selector.SelectedColors is { Count: > 0 } ? selector.SelectedColors[0] : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

    public static async Task<Color> DominantAsync(Uri image) =>
        await LoadUriAndSampleAsync(image, clampBrightness: true, fallback: Color.FromArgb(255, 32, 32, 32)).ConfigureAwait(false)
        ?? Color.FromArgb(255, 32, 32, 32);

    private static async Task<Color?> LoadUriAndSampleAsync(Uri image, bool clampBrightness, Color? fallback)
    {
        try
        {
            Stream rawStream;
            if (image.Scheme is "http" or "https")
            {
                var bytes = await StreamingShell.Client.DownloadAsync(image.AbsoluteUri, 4 * 1024 * 1024).ConfigureAwait(false);
                if (bytes is null || bytes.Length == 0) return fallback;
                rawStream = new MemoryStream(bytes);
            }
            else if (image.IsFile && File.Exists(image.LocalPath))
            {
                rawStream = File.OpenRead(image.LocalPath);
            }
            else
            {
                return fallback;
            }

            return await DominantFromStreamAsync(rawStream, clampBrightness, fallback).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return fallback;
        }
    }

    private static async Task<Color?> DominantFromStreamAsync(Stream rawStream, bool clampBrightness, Color? fallback)
    {
        try
        {
            using var owned = rawStream;
            using var input = owned.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(input);
            var transform = new BitmapTransform
            {
                ScaledWidth = SampleSize,
                ScaledHeight = SampleSize,
                InterpolationMode = BitmapInterpolationMode.Linear,
            };
            var data = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            var pixels = data.DetachPixelData();

            var colour = clampBrightness
                ? ArtworkColours.PageBackground(pixels, (int)SampleSize)
                : ArtworkColours.Accent(pixels, (int)SampleSize);
            return colour is { } rgb ? FromRgb(rgb) : fallback;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return fallback;
        }
    }
}
