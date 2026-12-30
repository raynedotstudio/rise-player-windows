using System;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Helpers;
using Microsoft.UI.Xaml;
using Rise.App.Player.Services;
using Windows.UI;

namespace Rise.App.Player;

// The colours that go with artwork, which the shared core finds (see ArtworkColours).
internal static class ArtistArtColor
{
    private static readonly Color Grey = Color.FromArgb(255, 32, 32, 32);

    // Light theme gets a pale tint of the colour with black text; dark theme gets a deep shade with white text.
    public static (Color Background, Color Text) ForTheme(Color source, bool lightTheme)
    {
        var colours = ArtworkColours.ForPage(ToRgb(source), lightTheme, Look.Current.Tone);
        return (FromRgb(colours.Background), FromRgb(colours.Text));
    }

    /// <summary>
    /// What to tint a window with for the song playing: the shade a page would have, which the theme's text can be read
    /// on. Null when there is no colour.
    /// </summary>
    public static Color? WindowTint(Color? artwork, ElementTheme theme) =>
        artwork is { } colour ? ForTheme(colour, theme == ElementTheme.Light).Background : null;

    // Whether the artwork reads as light or dark.
    public static bool IsLight(Color color) => ArtworkColours.IsLight(ToRgb(color));

    // Light tint in light mode (dark text), dark tint in dark mode (light text).
    public static Color BackgroundTint(Color? source, bool lightTheme) =>
        FromRgb(ArtworkColours.BarTint(source is { } color ? ToRgb(color) : null, lightTheme, Look.Current.Tone));

    internal static int ToRgb(Color color) => color.R << 16 | color.G << 8 | color.B;

    internal static Color FromRgb(int rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    /// <summary>A deep shade of what a picture is like, for the background of a page; grey when it has no colour.</summary>
    public static async Task<Color> DominantAsync(Uri image) => await ColourOfAsync(image, forPage: true).ConfigureAwait(false) ?? Grey;

    /// <summary>The liveliest colour there is a fair amount of in a picture; null when it has none.</summary>
    public static Task<Color?> VibrantAccentAsync(Uri image) => ColourOfAsync(image, forPage: false);

    // The accent, the bar and the player each ask for the playing song's colour. The core only works it out once.
    private static async Task<Color?> OfPlayingAsync(byte[] cover) =>
        await Task.Run(() => ArtworkColours.OfPlaying(cover)).ConfigureAwait(false) is { } rgb ? FromRgb(rgb) : null;

    private static async Task<Color?> ColourOfAsync(Uri image, bool forPage)
    {
        try
        {
            return await StreamingShell.Client.PictureColourAsync(image, forPage).ConfigureAwait(false) is { } rgb ? FromRgb(rgb) : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return null;
        }
    }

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
            return (await OfPlayingAsync(albumArt).ConfigureAwait(false), null);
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
}
