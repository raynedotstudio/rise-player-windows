using System;
using System.Threading.Tasks;

namespace Rise.App.Player;

/// <summary>
/// Turns an artist's logo in one shade of grey black or white where it would not stand out from the page. Logos in colour,
/// and those that do, stay as they are.
/// </summary>
internal static class ArtistLogoTint
{
    public static async Task<Uri> ForThemeAsync(Uri logo, bool lightTheme)
    {
        try
        {
            return new Uri(await Task.Run(() => PictureFolders.LogoFor(logo.LocalPath, lightTheme)));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            return logo;
        }
    }
}
