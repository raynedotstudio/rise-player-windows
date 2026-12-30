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

/// <summary>How videos are shown, and which of their tracks are used.</summary>
public sealed partial class SettingsVideoGroup : UserControl, ISettingsPart
{
    private bool initializing;

    public SettingsVideoGroup()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            ResponsiveWidth.SetMinimum(AutoResizeCombo, 180, e.NewSize.Width);
            ResponsiveWidth.SetMinimum(PreferredAudioLanguagesBox, 180, e.NewSize.Width);
            ResponsiveWidth.SetMinimum(PreferredSubtitleLanguagesBox, 180, e.NewSize.Width);
        };
    }

    internal SettingsViewModel Settings { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    public void SyncFromState()
    {
        initializing = true;
        try
        {
            ComboBoxTagHelper.SelectByTag(AutoResizeCombo, Preferences.AutoResize, selectFirstWhenMissing: true);
            var (audio, subtitles) = Preferences.PreferredTrackLanguages;
            PreferredAudioLanguagesBox.Text = audio;
            PreferredSubtitleLanguagesBox.Text = subtitles;
            EmbedExternalSubtitlesToggle.IsOn = Settings.EmbedExternalSubtitles;
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnAutoResizeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || AutoResizeCombo.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString();
        if (!string.IsNullOrEmpty(tag)) Preferences.AutoResize = tag;
    }

    private void OnPreferredLanguagesChanged(object sender, TextChangedEventArgs e)
    {
        if (initializing) return;
        Preferences.PreferredTrackLanguages = (PreferredAudioLanguagesBox.Text, PreferredSubtitleLanguagesBox.Text);
    }

    private void OnEmbedExternalSubtitlesToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Settings.EmbedExternalSubtitles = EmbedExternalSubtitlesToggle.IsOn;
    }
}
