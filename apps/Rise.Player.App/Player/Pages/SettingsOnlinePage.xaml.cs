using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>Settings for playing from the internet.</summary>
public sealed partial class SettingsOnlinePage : UserControl
{
    private bool initializing;

    public SettingsOnlinePage()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ResponsiveWidth.SetMinimum(StreamQualityCombo, 180, e.NewSize.Width);
    }

    internal SettingsViewModel Settings { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    internal void SetInitializing(bool value) => initializing = value;

    internal void SyncFromState()
    {
        var ytDlpMissing = !StreamingShell.Client.YtDlp.IsInstalled;
        StreamingYtDlpInfo.IsOpen = ytDlpMissing;
        StreamingYtDlpInfo.Visibility = ytDlpMissing.ToVisibility();
        initializing = true;
        try
        {
            StreamingEnabledToggle.IsOn = Preferences.StreamingEnabled;
            ComboBoxTagHelper.SelectByTag(StreamQualityCombo, Settings.StreamQuality, selectFirstWhenMissing: true);
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnStreamQualitySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || StreamQualityCombo.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString();
        if (!string.IsNullOrEmpty(tag)) Settings.StreamQuality = tag;
    }

    private void OnStreamingEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.StreamingEnabled = StreamingEnabledToggle.IsOn;
        StreamingLibraryStore.SettingsChanged();
    }

    private void OnGetYtDlpClick(object sender, RoutedEventArgs e) =>
        RiseDesktop.OpenLink("https://github.com/yt-dlp/yt-dlp#installation");
}
