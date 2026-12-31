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
    NowPlaying,
    Visualiser,
    PopOut,
    Lyrics,
    Behaviour,
    OnlineInfo,
    Storage,
    // These have dialogs that were made for them.
    Controls,
    Sidebar,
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
        new(SettingsGroup.Colours, SettingsPage.Personalise, "\uE8B9"),
        new(SettingsGroup.LibraryLook, SettingsPage.Personalise, "\uE8FD"),
        new(SettingsGroup.NowPlaying, SettingsPage.Personalise, "\uEC4F"),
        new(SettingsGroup.Visualiser, SettingsPage.Personalise, "\uEDA8"),
        new(SettingsGroup.PopOut, SettingsPage.Personalise, "\uEE49"),
        new(SettingsGroup.Lyrics, SettingsPage.Personalise, "\uF12E"),
        new(SettingsGroup.Behaviour, SettingsPage.Playback, "\uE962"),
        new(SettingsGroup.OnlineInfo, SettingsPage.Library, "\uE77B"),
        new(SettingsGroup.Storage, SettingsPage.Library, "\uEDA2"),
    ];
}
