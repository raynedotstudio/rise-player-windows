using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Rise.App.Player;

// Single source of truth for icon glyph codes. Reference these instead of inline \uXXXX literals.
public static class Icons
{
    public const string Play = "\uE768";
    public const string Pause = "\uE769";
    public const string Shuffle = "\uE8B1";
    public const string Add = "\uECC8";
    public const string Queue = "\uE8FD";
    public const string PlayNext = "\uF5EB";
    public const string Info = "\uE946";
    public const string Eject = "\uF847";
    public const string Artist = "\uE77B";
    public const string Album = "\uE93C";
    public const string Playlist = "\uE93F";
    public const string Properties = "\uF0E3";
    public const string Share = "\uE72D";
    public const string OpenInNewWindow = "\uE8A7";
    public const string Library = "\uF2CE";
    public const string VerticalTiles = "\uF0E2";
    public const string Open = "\uE8E5";
    public const string OpenFiles = "\uEA69";
    public const string OpenFolder = "\uE838";
    public const string OpenUrl = "\uE774";
    public const string OpenWith = "\uE7AC";
    public const string OpenFileLocation = "\uEC50";
    public const string AudioCd = "\uF414";
    public const string Dvd = "\uE958";
    public const string SeekBack = "\uED3C";
    public const string SeekForward = "\uED3D";
    public const string Delete = "\uE74D";
    public const string MoveUp = "\uE70E";
    public const string MoveDown = "\uE70D";
    public const string Export = "\uEDE1";
    public const string Rename = "\uE932";
    public const string Options = "\uE712";
    public const string Settings = "\uE713";
    public const string Customise = "\uE771";
    public const string Cast = "\uEC15";
    public const string Speed = "\uEC57";
    public const string Quality = "\uE7F4";
    public const string Tracks = "\uED1E";
    public const string Lyrics = "\uF12E";
    public const string CompactOverlay = "\uEE49";
    public const string Cover = "\uE91B";
    public const string Filter = "\uE71C";
    public const string Favourite = "\uE734";
    public const string FavouriteRemove = "\uE8D9";
    public const string SuggestLess = "\uE8E0";
    public const string SuggestNever = "\uE733";
    public const string Code = "\uE943";
    public const string Genre = "\uE8EC";
    public const string Calendar = "\uE787";
    public const string Recent = "\uE823";
    public const string Rating = "\uE734";
    public const string Duration = "\uE916";
    public const string Source = "\uE8F1";
    public const string Device = "\uE977";
    public const string ClearFilter = "\uE894";
    public const string Back = "\uE72B";
}

// Builds menu icons with the same font family as the rest of the app, so matching actions look identical in every flyout.
public static class MenuIcons
{
    private static readonly HashSet<string> MediaGlyphs = new(StringComparer.Ordinal)
    {
        Icons.Play, Icons.Pause, Icons.PlayNext, Icons.Playlist, Icons.AudioCd, Icons.SeekBack, Icons.SeekForward, Icons.VerticalTiles
    };

    public static FontIcon Create(string glyph, double size = 16)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = size };
        if (MediaGlyphs.Contains(glyph))
            icon.FontFamily = (FontFamily)Application.Current.Resources["MediaPlayerIcons"];
        return icon;
    }

    public static MenuFlyoutItem Item(string text, string? glyph, Action onClick)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = glyph is null ? null : Create(glyph) };
        item.Click += (_, _) => onClick();
        return item;
    }
}
