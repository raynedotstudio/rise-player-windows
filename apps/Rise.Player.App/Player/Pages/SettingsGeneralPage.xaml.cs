using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.ApplicationModel;

namespace Rise.App.Player;

/// <summary>Settings about the app as a whole: how it starts, its window, and what it remembers.</summary>
public sealed partial class SettingsGeneralPage : UserControl
{
    private bool initializing;

    public SettingsGeneralPage()
    {
        InitializeComponent();
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    internal SettingsViewModel Settings { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    internal void SetInitializing(bool value) => initializing = value;

    internal void SyncFromState()
    {
        initializing = true;
        try
        {
            StartInContentHubToggle.IsOn = Preferences.StartInContentHub;
            // Shows what was picked for this PC when nothing has been chosen.
            ComboBoxTagHelper.SelectByTag(PerformanceCombo, PerformancePlan.Current.Name, selectFirstWhenMissing: true);
            ComboBoxTagHelper.SelectByTag(LanguageCombo, Settings.Language);
            ShowRecentToggle.IsOn = Preferences.ShowRecentMedia;
            PositionHistoryToggle.IsOn = Preferences.PlaybackPositionHistory;
            AutoResumeToggle.IsOn = ResumeStore.AutoResume;
            AutoResumeToggle.IsEnabled = PositionHistoryToggle.IsOn;
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnStartInContentHubToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.StartInContentHub = StartInContentHubToggle.IsOn;
    }

    private void OnPerformanceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || PerformanceCombo.SelectedItem is not ComboBoxItem { Tag: string choice }) return;
        PlayerSettingsStore.Instance.Put(SettingKey.AppPerformance, choice);
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || LanguageCombo.SelectedItem is not ComboBoxItem { Tag: string tag, Content: string name }) return;
        Settings.SetLanguage(tag, name);
    }

    private void OnOpenDefaultAppsClick(object sender, RoutedEventArgs e) =>
        _ = ErrorDialog.Guard(XamlRoot, OpenDefaultAppsAsync);

    internal static Task OpenDefaultAppsAsync() => Task.Run(() =>
    {
        // Packaged apps that declare file types are addressed by their AUMID rather than a registered app name.
        var aumid = Uri.EscapeDataString($"{Package.Current.Id.FamilyName}!App");
        if (!RiseDesktop.OpenLink($"ms-settings:defaultapps?registeredAUMID={aumid}"))
            RiseDesktop.OpenLink("ms-settings:defaultapps");
    });

    private void OnShowRecentToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.ShowRecentMedia = ShowRecentToggle.IsOn;
        ViewModel.RefreshRecentlyPlayed();
    }

    private void OnClearRecentMediaClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ClearRecentlyPlayed();
    }

    private void OnPositionHistoryToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Preferences.PlaybackPositionHistory = PositionHistoryToggle.IsOn;
        AutoResumeToggle.IsEnabled = PositionHistoryToggle.IsOn;
    }

    private void OnAutoResumeToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        ResumeStore.SetAutoResume(AutoResumeToggle.IsOn);
    }

    private void OnClearPositionHistoryClick(object sender, RoutedEventArgs e)
    {
        ResumeStore.ClearAll();
    }
}
