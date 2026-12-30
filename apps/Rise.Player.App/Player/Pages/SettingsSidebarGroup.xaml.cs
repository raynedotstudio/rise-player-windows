using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>What the navigation pane lists.</summary>
public sealed partial class SettingsSidebarGroup : UserControl, ISettingsPart
{
    private bool syncingSidebar;

    public SettingsSidebarGroup()
    {
        InitializeComponent();
    }

    internal IPlayerSettings Preferences { get; set; } = null!;

    public void SyncFromState() => SyncSidebarToggles();

    private void SyncSidebarToggles()
    {
        syncingSidebar = true;
        try
        {
            SyncSidebarTogglesCore();
        }
        finally
        {
            syncingSidebar = false;
        }
    }

    private void SyncSidebarTogglesCore()
    {
        var layout = Preferences.SidebarLayout;
        SetSidebarSection(layout, SidebarLayout.SectionGeneral, SidebarGeneralToggle, null,
            (SidebarHomeToggle, SidebarHomeCard, "home"),
            (SidebarPlaylistsToggle, SidebarPlaylistsCard, "playlists"),
            (SidebarDevicesToggle, SidebarDevicesCard, "devices"),
            (SidebarNetworkToggle, SidebarNetworkCard, "network"),
            (SidebarAudioCdToggle, SidebarAudioCdCard, "cd"),
            (SidebarDvdToggle, SidebarDvdCard, "dvd"),
            (SidebarSearchToggle, SidebarSearchCard, "search"));
        SidebarDevicesCard.Visibility = ExtensionRegistry.HasDevices.ToVisibility();
        SetSidebarSection(layout, SidebarLayout.SectionMusic, SidebarMusicToggle, SidebarMusicHeaderToggle,
            (SidebarExploreToggle, SidebarExploreCard, "explore"),
            (SidebarSongsToggle, SidebarSongsCard, "songs"),
            (SidebarAlbumsToggle, SidebarAlbumsCard, "albums"),
            (SidebarArtistsToggle, SidebarArtistsCard, "artists"));
        SetSidebarSection(layout, SidebarLayout.SectionVideos, SidebarVideosToggle, SidebarVideosHeaderToggle,
            (SidebarAllVideosToggle, SidebarAllVideosCard, "videos"));
    }

    private static void SetSidebarSection(
        List<SidebarSection> layout, string sectionId, ToggleSwitch sectionToggle,
        ToggleSwitch? headerToggle, params (ToggleSwitch Toggle, SettingsCard Card, string ItemId)[] items)
    {
        var section = layout.First(s => s.Id == sectionId);
        sectionToggle.IsOn = section.Visible;
        if (headerToggle is not null) headerToggle.IsOn = section.ShowHeader;
        foreach (var (toggle, card, itemId) in items)
        {
            var entry = section.Items.First(i => i.Id == itemId);
            toggle.IsOn = entry.Visible;
            card.IsEnabled = section.Visible;
        }
    }

    private void OnSidebarSectionToggled(object sender, RoutedEventArgs e)
    {
        if (syncingSidebar) return;
        var toggle = (ToggleSwitch)sender;
        var sectionId = toggle == SidebarGeneralToggle ? SidebarLayout.SectionGeneral
            : toggle == SidebarMusicToggle ? SidebarLayout.SectionMusic
            : SidebarLayout.SectionVideos;
        var layout = Preferences.SidebarLayout;
        layout.First(s => s.Id == sectionId).Visible = toggle.IsOn;
        Preferences.SidebarLayout = layout;
        SyncSidebarToggles();
    }

    private void OnSidebarHeaderToggled(object sender, RoutedEventArgs e)
    {
        if (syncingSidebar) return;
        var toggle = (ToggleSwitch)sender;
        var sectionId = toggle == SidebarMusicHeaderToggle ? SidebarLayout.SectionMusic : SidebarLayout.SectionVideos;
        var layout = Preferences.SidebarLayout;
        layout.First(s => s.Id == sectionId).ShowHeader = toggle.IsOn;
        Preferences.SidebarLayout = layout;
    }

    private void OnSidebarItemToggled(object sender, RoutedEventArgs e)
    {
        if (syncingSidebar) return;
        var toggle = (ToggleSwitch)sender;
        var layout = Preferences.SidebarLayout;
        var entry = layout.SelectMany(s => s.Items).FirstOrDefault(i => ItemToggle(i.Id) == toggle);
        if (entry is null) return;
        entry.Visible = toggle.IsOn;
        Preferences.SidebarLayout = layout;
    }

    private ToggleSwitch? ItemToggle(string itemId) => itemId switch
    {
        "home" => SidebarHomeToggle,
        "playlists" => SidebarPlaylistsToggle,
        "devices" => SidebarDevicesToggle,
        "network" => SidebarNetworkToggle,
        "cd" => SidebarAudioCdToggle,
        "dvd" => SidebarDvdToggle,
        "search" => SidebarSearchToggle,
        "explore" => SidebarExploreToggle,
        "songs" => SidebarSongsToggle,
        "albums" => SidebarAlbumsToggle,
        "artists" => SidebarArtistsToggle,
        "videos" => SidebarAllVideosToggle,
        _ => null,
    };
}
