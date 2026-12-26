using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using Rise.App.Player.Services;

namespace Rise.App.Player;

public sealed partial class SettingsPlaybackPage : UserControl
{
    private bool initializing;

    public SettingsPlaybackPage()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ApplyResponsiveWidths(e.NewSize.Width);
        Loaded += (_, _) => ShowHeldBack();
    }

    // There only while Smart queue was told to hold some songs back.
    private void ShowHeldBack()
    {
        var (less, never) = SuggestionStore.Count;
        HeldBackCard.Visibility = (less + never > 0).ToVisibility();
        HeldBackCard.Description = Strings.Format("Settings_HeldBack_Count", less, never);
    }

    private void OnShortcutsClick(object sender, RoutedEventArgs e) =>
        _ = ErrorDialog.Guard(XamlRoot, async () => await new ShortcutsDialog { XamlRoot = XamlRoot }.ShowInAppThemeAsync());

    private void OnClearHeldBackClick(object sender, RoutedEventArgs e) => ViewModel.Run(() =>
    {
        SuggestionStore.Clear();
        ShowHeldBack();
        return System.Threading.Tasks.Task.CompletedTask;
    });

    // Shrinks fixed-width controls on narrow sidebars so no setting is clipped.
    private void ApplyResponsiveWidths(double width)
    {
        if (width <= 0) return;
        ResponsiveWidth.SetMinimum(AudioDeviceCombo, 180, width);
        ResponsiveWidth.SetMinimum(SeekBackCombo, 180, width);
        ResponsiveWidth.SetMinimum(SeekForwardCombo, 180, width);
        ResponsiveWidth.SetMinimum(AutoResizeCombo, 180, width);
        ResponsiveWidth.SetMinimum(PreferredAudioLanguagesBox, 180, width);
        ResponsiveWidth.SetMinimum(PreferredSubtitleLanguagesBox, 180, width);
        ResponsiveWidth.SetMinimum(SoundProfileCombo, 180, width);
        var sliderWidth = Math.Clamp(width - 96, 96, 200);
        if (Math.Abs(VolumeBoostSlider.Width - sliderWidth) > 0.5) VolumeBoostSlider.Width = sliderWidth;
        var labelWidth = Math.Min(70, Math.Max(36, width - sliderWidth - 120));
        if (Math.Abs(VolumeBoostLabel.MinWidth - labelWidth) > 0.5) VolumeBoostLabel.MinWidth = labelWidth;
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    internal SettingsViewModel Settings { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    internal void SyncFromState()
    {
        OpenEqualiserCard.Command = ViewModel.OpenEqualiserCommand;
        initializing = true;
        try
        {
            CrossfadeExpander.MinSeconds = Preferences.MinCrossfadeSeconds;
            CrossfadeExpander.MaxSeconds = Preferences.MaxCrossfadeSeconds;
            CrossfadeExpander.IsEnabled = Settings.CrossfadeEnabled;
            CrossfadeExpander.Seconds = Settings.CrossfadeSeconds;
            ComboBoxTagHelper.SelectByTag(SeekBackCombo, ViewModel.SeekBackSeconds.ToString(), selectFirstWhenMissing: true);
            ComboBoxTagHelper.SelectByTag(SeekForwardCombo, ViewModel.SeekForwardSeconds.ToString(), selectFirstWhenMissing: true);
            ComboBoxTagHelper.SelectByTag(SoundProfileCombo, ViewModel.SoundProfile.ToString(), selectFirstWhenMissing: true);
            var (audioLangs, subLangs) = Preferences.PreferredTrackLanguages;
            PreferredAudioLanguagesBox.Text = audioLangs;
            PreferredSubtitleLanguagesBox.Text = subLangs;
            VolumeBoostSlider.Value = Preferences.VolumeBoostPercent;
            UpdateVolumeBoostLabel((int)VolumeBoostSlider.Value);
            ComboBoxTagHelper.SelectByTag(AutoResizeCombo, Preferences.AutoResize, selectFirstWhenMissing: true);
            SyncAudioDeviceCombo();
        }
        finally
        {
            initializing = false;
        }
    }

    private void OnVolumeBoostChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        var percent = (int)Math.Round(e.NewValue / 25.0) * 25;
        UpdateVolumeBoostLabel(percent);
        if (initializing) return;
        Preferences.VolumeBoostPercent = percent;
        ViewModel.ApplyVolumeBoost();
    }

    private void UpdateVolumeBoostLabel(int percent) =>
        VolumeBoostLabel.Text = percent == 0 ? Strings.Get("Settings_VolumeBoost_None.Text") : $"+{percent}%";

    private void OnSeekBackSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TryGetSelectedSeconds(SeekBackCombo, out var seconds))
            ViewModel.SeekBackSeconds = seconds;
    }

    private void OnSeekForwardSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TryGetSelectedSeconds(SeekForwardCombo, out var seconds))
            ViewModel.SeekForwardSeconds = seconds;
    }

    private bool TryGetSelectedSeconds(ComboBox combo, out int seconds)
    {
        seconds = 0;
        return !initializing
            && combo.SelectedItem is ComboBoxItem item
            && int.TryParse(item.Tag?.ToString(), out seconds);
    }

    private void OnAutoResizeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || AutoResizeCombo.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString();
        if (!string.IsNullOrEmpty(tag)) Preferences.AutoResize = tag;
    }

    internal void ApplyComponentStates(bool equaliserInstalled) =>
        EqualiserSection.Visibility = equaliserInstalled.ToVisibility();

    internal void SetInitializing(bool value) => initializing = value;

    private void OnCrossfadeEnabledChanged(object sender, EventArgs e)
    {
        if (initializing) return;
        Settings.CrossfadeEnabled = CrossfadeExpander.IsEnabled;
    }

    private void OnCrossfadeSecondsChanged(object sender, EventArgs e)
    {
        if (initializing) return;
        Settings.CrossfadeSeconds = CrossfadeExpander.Seconds;
    }

    private void OnPreferredLanguagesChanged(object sender, TextChangedEventArgs e)
    {
        if (initializing) return;
        Preferences.PreferredTrackLanguages = (PreferredAudioLanguagesBox.Text, PreferredSubtitleLanguagesBox.Text);
    }

    private void SyncAudioDeviceCombo()
    {
        var devices = ViewModel.GetAudioDevices();
        if (devices.Count == 0)
        {
            AudioDeviceCombo.ItemsSource = new List<AudioDeviceInfo> { new(string.Empty, Strings.Get("Settings_AudioDevice_None.Text")) };
            AudioDeviceCombo.SelectedIndex = 0;
            AudioDeviceCombo.IsEnabled = false;
            return;
        }

        // The default entry (empty name) lets mpv choose the output device.
        var items = new List<AudioDeviceInfo> { new(string.Empty, Strings.Get("Settings_AudioDevice_Default.Text")) };
        items.AddRange(devices);
        AudioDeviceCombo.IsEnabled = true;
        AudioDeviceCombo.ItemsSource = items;
        var saved = Settings.AudioDevice;
        AudioDeviceCombo.SelectedItem = items.FirstOrDefault(d => d.Name == saved) ?? items[0];
    }

    private void OnAudioDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || AudioDeviceCombo.SelectedItem is not AudioDeviceInfo device) return;
        Settings.AudioDevice = device.Name;
    }

    private void OnSoundProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || SoundProfileCombo.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString();
        if (!string.IsNullOrEmpty(tag))
            ViewModel.SelectSoundProfileCommand.Execute(tag);
    }
}
