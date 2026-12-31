using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>The icons of the sidebar and page titles: the ones the rest of the app has, or the same ones in colour when the user asks for it.</summary>
internal static class SidebarIcons
{
    // The parts of the sidebar that are not pages.
    internal const string Device = "device";
    internal const string Favourites = "favourites";
    internal const string Add = "add";
    internal const string Settings = "settings";
    internal const string Profile = "profile";

    // The largest size in the sidebar. All smaller ones share its pictures.
    private const double SidebarSize = 18;

    // One picture for each at each size, shared by all that show it. Used on the UI thread only.
    private static readonly Dictionary<(string Name, double Size), SvgImageSource> Pictures = [];

    internal static bool AreColourful => PlayerSettingsStore.Instance.IsOn(SettingKey.HubColourfulIcons);

    /// <param name="glyph">Shown in place of the usual one while the icons are not colourful.</param>
    internal static IconElement Create(string id, double size = 16, string? glyph = null) => Create(id, size, AreColourful, glyph);

    internal static IconElement Create(string id, double size, bool isColourful, string? glyph = null)
    {
        // Adding a playlist is something to do, not somewhere to go, so its icon stays plain.
        if (isColourful && id != Add) return new ImageIcon { Source = PictureOf(PictureNameOf(id), Math.Max(size, SidebarSize)), Width = size, Height = size };
        return new FontIcon { Glyph = glyph ?? GlyphOf(id), FontFamily = FontOf(id), FontSize = size };
    }

    private static SvgImageSource PictureOf(string name, double size)
    {
        if (!Pictures.TryGetValue((name, size), out var picture))
        {
            Pictures[(name, size)] = picture = new SvgImageSource(new Uri($"ms-appx:///Assets/App/Sidebar/{name}.svg"))
            {
                // Twice the size it is shown at, so it stays sharp on a high resolution screen.
                RasterizePixelWidth = size * 2,
                RasterizePixelHeight = size * 2,
            };
        }
        return picture;
    }

    private static string PictureNameOf(string id) => id switch
    {
        "home" or "explore" or "search" or "playlists" or "devices" or "cd" or "dvd" or "songs" or "artists" or "albums" or "videos"
            or Device or Favourites or Settings or Profile => id,
        SidebarLayout.Devices => "devices",
        SidebarLayout.Library => "library",
        SidebarLayout.Music => "music",
        SidebarLayout.Videos => "videolibrary",
        _ => "group",
    };

    private static string GlyphOf(string id) => id switch
    {
        "home" => "\uE80F",
        "search" => "\uE721",
        "explore" => "\uE000",
        "cd" => Icons.AudioCd,
        "dvd" => Icons.Dvd,
        "devices" or SidebarLayout.Devices => "\uE88E",
        "songs" => "\uEC4F",
        "albums" => "\uED3B",
        "artists" => "\uE716",
        "playlists" => Icons.Playlist,
        "videos" => "\uE8B2",
        Device => Icons.Device,
        Favourites => Icons.Favourite,
        Add => "\uE710",
        Settings => Icons.Settings,
        Profile => Icons.Artist,
        SidebarLayout.Library => Icons.Source,
        SidebarLayout.Music => "\uE8D6",
        SidebarLayout.Videos => "\uE714",
        _ => "\uE8B7",
    };

    private static FontFamily FontOf(string id) =>
        (FontFamily)Application.Current.Resources[id switch
        {
            "cd" or "albums" or "playlists" => "MediaPlayerIcons",
            "explore" => "RiseIcons",
            _ => "SymbolThemeFontFamily",
        }];
}
