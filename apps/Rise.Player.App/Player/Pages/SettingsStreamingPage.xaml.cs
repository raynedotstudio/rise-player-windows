using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;

namespace Rise.App.Player;

/// <summary>Settings for music services and for playing from the internet.</summary>
public sealed partial class SettingsStreamingPage : UserControl
{
    private bool initializing;

    public SettingsStreamingPage()
    {
        StreamingServices = new StreamingServicesSettingsViewModel(new StreamingAuthService(() => XamlRoot), new UiDispatcher(DispatcherQueue));
        InitializeComponent();
        SizeChanged += (_, e) => ResponsiveWidth.SetMinimum(StreamQualityCombo, 180, e.NewSize.Width);
        Loaded += (_, _) => StreamingServices.Subscribe();
        Unloaded += (_, _) => StreamingServices.Unsubscribe();
    }

    public StreamingServicesSettingsViewModel StreamingServices { get; }

    internal SettingsViewModel Settings { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    internal void SetInitializing(bool value) => initializing = value;

    internal void SyncFromState()
    {
        var ytDlpMissing = !StreamingShell.Client.YtDlp.IsInstalled;
        StreamingYtDlpInfo.IsOpen = ytDlpMissing;
        StreamingYtDlpInfo.Visibility = ytDlpMissing.ToVisibility();
        StreamingServices.Refresh();
        initializing = true;
        try
        {
            StreamingEnabledToggle.IsOn = Preferences.StreamingEnabled;
            UpdateStreamingPanelState();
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
        UpdateStreamingPanelState();
        if (initializing) return;
        Preferences.StreamingEnabled = StreamingEnabledToggle.IsOn;
        StreamingLibraryStore.SettingsChanged();
    }

    private void UpdateStreamingPanelState()
    {
        var enabled = StreamingEnabledToggle.IsOn;
        foreach (var child in StreamingOptionsPanel.Children)
            if (child is Control control) control.IsEnabled = enabled;
        StreamingOptionsPanel.Opacity = enabled ? 1 : 0.5;
    }

    private void OnGetYtDlpClick(object sender, RoutedEventArgs e) =>
        _ = Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/yt-dlp/yt-dlp#installation"));
}
