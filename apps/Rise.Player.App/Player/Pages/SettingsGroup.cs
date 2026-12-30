using Microsoft.UI.Xaml;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>A part of the settings that is filled in from what is saved.</summary>
internal interface ISettingsPart
{
    void SyncFromState();
}

/// <summary>Settings that open in a dialog of their own from a card on one of the pages.</summary>
public enum SettingsGroup
{
    Notifications,
    Colours,
    LibraryLook,
    Sidebar,
    NowPlaying,
    Visualiser,
    PopOut,
    Lyrics,
    Behaviour,
    OnlineInfo,
    Storage,
    // These have dialogs that were made for them.
    Controls,
    Subtitles,
    Shortcuts,
}

/// <summary>A group whose settings the search looks through, and the page its card is on.</summary>
internal sealed record SettingsGroupPlace(SettingsGroup Group, SettingsPage Page, string Glyph)
{
    internal string Title => Strings.Get($"Settings_Group_{Group}.Header");

    internal string Hint => Strings.Get($"Settings_Group_{Group}.Description");

    internal static readonly SettingsGroupPlace[] All =
    [
        new(SettingsGroup.Notifications, SettingsPage.General, "\uEA8F"),
        new(SettingsGroup.Colours, SettingsPage.Appearance, "\uE8B9"),
        new(SettingsGroup.LibraryLook, SettingsPage.Library, "\uE8FD"),
        new(SettingsGroup.Sidebar, SettingsPage.Appearance, "\uE8A0"),
        new(SettingsGroup.NowPlaying, SettingsPage.Player, "\uEC4F"),
        new(SettingsGroup.Visualiser, SettingsPage.Player, "\uEDA8"),
        new(SettingsGroup.PopOut, SettingsPage.Player, "\uEE49"),
        new(SettingsGroup.Lyrics, SettingsPage.Player, "\uF12E"),
        new(SettingsGroup.Behaviour, SettingsPage.Player, "\uE962"),
        new(SettingsGroup.OnlineInfo, SettingsPage.Library, "\uE77B"),
        new(SettingsGroup.Storage, SettingsPage.Library, "\uEDA2"),
    ];
}
