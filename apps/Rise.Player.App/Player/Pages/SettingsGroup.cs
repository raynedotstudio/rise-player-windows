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
    PopOut,
    Lyrics,
    Behaviour,
    Video,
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
        new(SettingsGroup.Colours, SettingsPage.Appearance, "\uE790"),
        new(SettingsGroup.LibraryLook, SettingsPage.Appearance, "\uE8FD"),
        new(SettingsGroup.Sidebar, SettingsPage.Appearance, "\uE8A0"),
        new(SettingsGroup.NowPlaying, SettingsPage.Appearance, "\uEC4F"),
        new(SettingsGroup.PopOut, SettingsPage.Appearance, "\uEE49"),
        new(SettingsGroup.Lyrics, SettingsPage.Appearance, "\uF12E"),
        new(SettingsGroup.Behaviour, SettingsPage.Playback, "\uE962"),
        new(SettingsGroup.Video, SettingsPage.Playback, "\uE8B2"),
        new(SettingsGroup.OnlineInfo, SettingsPage.Library, "\uE77B"),
        new(SettingsGroup.Storage, SettingsPage.Library, "\uEDA2"),
    ];
}
