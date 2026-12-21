using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Windows.ApplicationModel.DataTransfer;

namespace Rise.App.Player;

public sealed partial class SettingsPlaybackPage : UserControl
{

    private bool initializing;

    public SettingsPlaybackPage()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ApplyResponsiveWidths(e.NewSize.Width);
    }

    // Shrinks fixed-width controls on narrow sidebars so no setting is clipped.
    private void ApplyResponsiveWidths(double width)
    {
        if (width <= 0) return;
        var comboBudget = Math.Clamp(width - 96, 96, 180);
        SetResponsiveMinWidth(AudioDeviceCombo, comboBudget);
        SetResponsiveMinWidth(SeekBackCombo, comboBudget);
        SetResponsiveMinWidth(SeekForwardCombo, comboBudget);
        SetResponsiveMinWidth(AutoResizeCombo, comboBudget);
        SetResponsiveMinWidth(PreferredAudioLanguagesBox, comboBudget);
        SetResponsiveMinWidth(PreferredSubtitleLanguagesBox, comboBudget);
        SetResponsiveMinWidth(StreamQualityCombo, comboBudget);
        SetResponsiveMinWidth(SoundProfileCombo, comboBudget);
        var sliderWidth = Math.Clamp(width - 96, 96, 200);
        if (Math.Abs(VolumeBoostSlider.Width - sliderWidth) > 0.5) VolumeBoostSlider.Width = sliderWidth;
        var labelWidth = Math.Min(70, Math.Max(36, width - sliderWidth - 120));
        if (Math.Abs(VolumeBoostLabel.MinWidth - labelWidth) > 0.5) VolumeBoostLabel.MinWidth = labelWidth;
    }

    private static void SetResponsiveMinWidth(FrameworkElement element, double budget)
    {
        if (Math.Abs(element.MinWidth - budget) > 0.5) element.MinWidth = budget;
    }

    public PlayerViewModel ViewModel { get; set; } = null!;

    public LyricsSettingsViewModel Lyrics { get; } = new();

    internal SettingsViewModel Settings { get; set; } = null!;

    internal IPlayerSettings Preferences { get; set; } = null!;

    internal void SyncFromState()
    {
        OpenEqualiserCard.Command = ViewModel.OpenEqualiserCommand;
        var ytDlpMissing = !YtDlp.IsInstalled();
        StreamingYtDlpInfo.IsOpen = ytDlpMissing;
        StreamingYtDlpInfo.Visibility = ytDlpMissing.ToVisibility();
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
            EmbedExternalSubtitlesToggle.IsOn = Settings.EmbedExternalSubtitles;
            var (audioLangs, subLangs) = Preferences.PreferredTrackLanguages;
            PreferredAudioLanguagesBox.Text = audioLangs;
            PreferredSubtitleLanguagesBox.Text = subLangs;
            VolumeBoostSlider.Value = Preferences.VolumeBoostPercent;
            UpdateVolumeBoostLabel((int)VolumeBoostSlider.Value);
            ComboBoxTagHelper.SelectByTag(AutoResizeCombo, Preferences.AutoResize, selectFirstWhenMissing: true);
            StreamingEnabledToggle.IsOn = Preferences.StreamingEnabled;
            UpdateStreamingPanelState();
            ComboBoxTagHelper.SelectByTag(StreamQualityCombo, Settings.StreamQuality, selectFirstWhenMissing: true);
            SyncAudioDeviceCombo();
        }
        finally
        {
            initializing = false;
        }
        RefreshLyricsExtensionState();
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

    // Re-reads the lyrics extension state so the section greys out or enables after an install or removal.
    internal void RefreshLyricsExtensionState()
    {
        LyricsSection.Opacity = Lyrics.IsExtensionLoaded ? 1 : 0.5;
        LyricsSection.IsHitTestVisible = Lyrics.IsExtensionLoaded;
        _ = ErrorDialog.Guard(XamlRoot, Lyrics.LoadAsync);
    }

    internal void ResetFromDefaults() => _ = ErrorDialog.Guard(XamlRoot, Lyrics.ResetAsync);

    private void OnManageLyricsProvidersClick(object sender, RoutedEventArgs e) =>
        _ = ErrorDialog.Guard(XamlRoot, async () =>
        {
            LyricsProvidersDialog.XamlRoot = XamlRoot;
            await LyricsProvidersDialog.ShowAsync();
        });

    // BringIntoView scrolls every enclosing ScrollViewer, including the settings page's outer one.
    internal event Action? SubtitleOptionsRequested;

    private void OnMoreSubtitleOptionsClick(object sender, RoutedEventArgs e) =>
        SubtitleOptionsRequested?.Invoke();

    internal void ScrollToSubtitles() => PlaybackSubtitlesSection.StartBringIntoView();

    internal void ApplyComponentStates(bool equaliserInstalled) =>
        EqualiserSection.Visibility = equaliserInstalled.ToVisibility();

    internal void SetSoundProfileTag(string tag) => ComboBoxTagHelper.SelectByTag(SoundProfileCombo, tag, selectFirstWhenMissing: true);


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




    private void OnEmbedExternalSubtitlesToggled(object sender, RoutedEventArgs e)
    {
        if (initializing) return;
        Settings.EmbedExternalSubtitles = EmbedExternalSubtitlesToggle.IsOn;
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

    private void OnSoundProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || SoundProfileCombo.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString();
        if (!string.IsNullOrEmpty(tag))
            ViewModel.SelectSoundProfileCommand.Execute(tag);
    }
}

// One now-playing bar control as shown in settings: its icon and label.
internal sealed record TransportChip(TransportControl Control, string Glyph, FontFamily Font, string Label)
{
    private static readonly FontFamily Segoe = new("Segoe Fluent Icons");

    internal static TransportChip For(TransportControl control)
    {
        var media = (FontFamily)Application.Current.Resources["MediaPlayerIcons"];
        return control switch
        {
            TransportControl.Play => new(control, "\uE768", Segoe, "Play"),
            TransportControl.SkipBack => new(control, "\uED3C", media, "Skip back"),
            TransportControl.Previous => new(control, "\uE892", Segoe, "Previous"),
            TransportControl.Next => new(control, "\uE893", Segoe, "Next"),
            TransportControl.SkipForward => new(control, "\uED3D", media, "Skip forward"),
            TransportControl.Chapters => new(control, "\uE8FD", Segoe, "Chapters"),
            TransportControl.Time => new(control, "\uE916", Segoe, "Time"),
            TransportControl.Volume => new(control, "\uE995", Segoe, "Volume"),
            TransportControl.Tracks => new(control, "\uED1E", Segoe, "Subtitles"),
            TransportControl.Lyrics => new(control, "\uF12E", Segoe, "Lyrics"),
            TransportControl.Queue => new(control, "\uE90B", Segoe, "Queue"),
            TransportControl.Fit => new(control, "\uE799", Segoe, "Zoom"),
            TransportControl.FullScreen => new(control, "\uE740", Segoe, "Full screen"),
            TransportControl.Speed => new(control, "\uEC57", Segoe, "Speed"),
            TransportControl.Share => new(control, "\uE72D", Segoe, "Share"),
            TransportControl.Cast => new(control, "\uEC15", Segoe, "Cast"),
            TransportControl.Open => new(control, "\uE8E5", Segoe, "Open"),
            TransportControl.OpenFileLocation => new(control, "\uEC50", Segoe, "Show in File Explorer"),
            TransportControl.Shuffle => new(control, "\uE8B1", Segoe, "Shuffle"),
            TransportControl.Repeat => new(control, "\uE8EE", Segoe, "Repeat"),
            _ => new(control, "\uE713", Segoe, "Settings")
        };
    }
}