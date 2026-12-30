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

/// <summary>What is fetched from the internet about artists and albums.</summary>
public sealed partial class SettingsOnlineInfoGroup : UserControl, ISettingsPart
{
    private bool initializing;

    public SettingsOnlineInfoGroup()
    {
        InitializeComponent();
    }

    internal IPlayerSettings Preferences { get; set; } = null!;

    public void SyncFromState()
    {
        initializing = true;
        try
        {
            InternetArtistArtToggle.IsOn = Preferences.InternetArtistArt;
            AnimatedArtToggle.IsOn = Preferences.AnimatedArt;
            ArtistInfoToggle.IsOn = Preferences.ArtistInfo;
            AlbumInfoToggle.IsOn = Preferences.AlbumInfo;
            SimilarArtistsToggle.IsOn = Preferences.SimilarArtists;
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnInternetArtistArtToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.InternetArtistArt = InternetArtistArtToggle.IsOn;
    }

    private void OnAnimatedArtToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.AnimatedArt = AnimatedArtToggle.IsOn;
    }

    private void OnArtistInfoToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.ArtistInfo = ArtistInfoToggle.IsOn;
    }

    private void OnAlbumInfoToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.AlbumInfo = AlbumInfoToggle.IsOn;
    }

    private void OnSimilarArtistsToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.SimilarArtists = SimilarArtistsToggle.IsOn;
    }
}
