using Rise.Library.Native;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;

namespace Rise.App.Player;

// Owns the persisted playback and personalisation preferences shown on the settings pages.
internal sealed partial class SettingsViewModel : ObservableObject
{
    public const int MaxCustomColours = 8;

    private readonly PlayerViewModel player;
    private readonly IPlayerSettings settings;

    // True while the constructor copies persisted values in, so change hooks don't write them back.
    private bool loading = true;

    [ObservableProperty]
    public partial bool CrossfadeEnabled { get; set; }

    [ObservableProperty]
    public partial int CrossfadeSeconds { get; set; }

    [ObservableProperty]
    public partial bool SmartVolume { get; set; }

    [ObservableProperty]
    public partial bool EmbedExternalSubtitles { get; set; }

    [ObservableProperty]
    public partial string AudioDevice { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StreamQuality { get; set; } = "auto";

    [ObservableProperty]
    public partial bool BrowserCookies { get; set; }

    [ObservableProperty]
    public partial bool SmartQueue { get; set; }

    [ObservableProperty]
    public partial SubtitleStyle SubtitleStyle { get; set; } = SubtitleStyle.Default;

    [ObservableProperty]
    public partial ElementTheme Theme { get; set; }

    [ObservableProperty]
    public partial string VisualiserColourSource { get; set; } = "AlbumArt";

    [ObservableProperty]
    public partial bool AmmShowMenu { get; set; }

    [ObservableProperty]
    public partial bool AmmShowProperties { get; set; }

    [ObservableProperty]
    public partial bool AmmShowConvert { get; set; }

    [ObservableProperty]
    public partial List<string> CustomVisualiserColours { get; set; } = [];

    public SettingsViewModel(PlayerViewModel player, IPlayerSettings settings)
    {
        this.player = player;
        this.settings = settings;
        Load();
    }

    // Shows what is stored, without taking that for a change.
    internal void Load()
    {
        loading = true;
        CrossfadeEnabled = settings.CrossfadeEnabled;
        CrossfadeSeconds = settings.CrossfadeSeconds;
        SmartVolume = settings.SmartVolume;
        EmbedExternalSubtitles = settings.EmbedExternalSubtitles;
        SubtitleStyle = settings.SubtitleStyle;
        Theme = settings.Theme;
        VisualiserColourSource = settings.VisualiserColourSource;
        (AmmShowMenu, AmmShowProperties, AmmShowConvert) = settings.AmmContextMenu;
        CustomVisualiserColours = settings.CustomVisualiserColours;
        AudioDevice = settings.AudioDevice;
        StreamQuality = settings.StreamQuality;
        SmartQueue = settings.SmartQueue;
        BrowserCookies = settings.BrowserCookies;
        loading = false;
    }

    public event Action<ElementTheme>? ThemeChanged;

    public bool IsCustomColourSource => VisualiserColourSource == "Custom";

    public bool CanAddCustomColour => CustomVisualiserColours.Count < MaxCustomColours;

    public bool CanRemoveCustomColour => CustomVisualiserColours.Count > 1;

    partial void OnCrossfadeEnabledChanged(bool value)
    {
        if (loading) return;
        settings.CrossfadeEnabled = value;
        player.ApplyCrossfadeSettings();
    }

    partial void OnCrossfadeSecondsChanged(int value)
    {
        if (loading) return;
        settings.CrossfadeSeconds = value;
        player.ApplyCrossfadeSettings();
    }

    partial void OnSmartVolumeChanged(bool value)
    {
        if (loading) return;
        settings.SmartVolume = value;
        player.ApplySmartVolume();
    }

    partial void OnEmbedExternalSubtitlesChanged(bool value)
    {
        if (!loading) settings.EmbedExternalSubtitles = value;
    }

    partial void OnAudioDeviceChanged(string value)
    {
        if (loading) return;
        settings.AudioDevice = value;
        player.SetAudioDevice(value);
    }

    partial void OnStreamQualityChanged(string value)
    {
        if (!loading) settings.StreamQuality = value;
    }

    partial void OnBrowserCookiesChanged(bool value)
    {
        if (!loading) settings.BrowserCookies = value;
    }

    // Turned on during the last song, it adds songs at once.
    partial void OnSmartQueueChanged(bool value)
    {
        if (loading) return;
        settings.SmartQueue = value;
        if (value) player.ExtendQueueIfRunningOut();
    }

    partial void OnSubtitleStyleChanged(SubtitleStyle value)
    {
        if (loading) return;
        settings.SubtitleStyle = value;
        player.ApplySubtitleStyle();
    }

    partial void OnThemeChanged(ElementTheme value)
    {
        if (loading) return;
        settings.Theme = value;
        ThemeChanged?.Invoke(value);
    }

    partial void OnVisualiserColourSourceChanged(string value)
    {
        if (loading) return;
        settings.VisualiserColourSource = value;
        OnPropertyChanged(nameof(IsCustomColourSource));
        player.RefreshVisualiserPalette();
    }

    partial void OnAmmShowMenuChanged(bool value)
    {
        if (!loading) SaveAmmMenu();
    }

    partial void OnAmmShowPropertiesChanged(bool value)
    {
        if (!loading) SaveAmmMenu();
    }

    partial void OnAmmShowConvertChanged(bool value)
    {
        if (!loading) SaveAmmMenu();
    }

    [RelayCommand]
    private void AddCustomColour()
    {
        if (!CanAddCustomColour) return;
        var colours = new List<string>(CustomVisualiserColours) { PlayerSettingsStore.DefaultCustomColour };
        SaveCustomColours(colours);
    }

    [RelayCommand]
    private void RemoveCustomColour(int index)
    {
        if (!CanRemoveCustomColour || index < 0 || index >= CustomVisualiserColours.Count) return;
        var colours = new List<string>(CustomVisualiserColours);
        colours.RemoveAt(index);
        SaveCustomColours(colours);
    }

    public void SetCustomColour(int index, string hex)
    {
        if (index < 0 || index >= CustomVisualiserColours.Count) return;
        var colours = new List<string>(CustomVisualiserColours);
        colours[index] = hex;
        SaveCustomColours(colours);
    }

    public string Language => settings.Language;

    /// <summary>Puts settings back to their defaults, and the app to match. The lyrics extension resets its own.</summary>
    internal async Task ResetAsync(SettingsArea area)
    {
        var hadFont = area.Keys.Contains(SettingKey.AppFont) && PlayerSettingsStore.Instance.Choice(SettingKey.AppFont).Length > 0;
        PlayerSettingsStore.Instance.Reset(area.Keys);
        Load();
        OnPropertyChanged(nameof(IsCustomColourSource));
        OnPropertyChanged(nameof(CanAddCustomColour));
        OnPropertyChanged(nameof(CanRemoveCustomColour));

        // The player takes up the rest.
        foreach (var part in SettingsRenewal.Of(area.Keys, area.HasSound))
        {
            if (part == RenewedPart.Theme) ThemeChanged?.Invoke(Theme);
            else if (part == RenewedPart.Shortcuts) ShortcutStore.ResetAll();
            else if (part == RenewedPart.StreamingLibrary) StreamingLibraryStore.SettingsChanged();
            else if (part == RenewedPart.ShellMenu && ShellContextMenuRegistrar.IsAmmInstalled()) ExtensionLifecycle.RefreshShellMenuInBackground();
        }
        await player.TakeUpSettingsAsync(area);
        if (hadFont) player.RequestRestart(Strings.Get("Settings_AppFont_Restart.Text"));
    }

    /// <summary>Persists the chosen language and asks for a restart when it changes.</summary>
    public void SetLanguage(string tag, string displayName)
    {
        if (tag == Language) return;
        settings.Language = tag;
        player.RequestRestart(Strings.Format("Settings_Language_RestartBar.Title", displayName));
    }

    private void SaveAmmMenu()
    {
        settings.AmmContextMenu = (AmmShowMenu, AmmShowProperties, AmmShowConvert);
        ExtensionLifecycle.RefreshShellMenuInBackground();
    }

    private void SaveCustomColours(List<string> colours)
    {
        settings.CustomVisualiserColours = colours;
        CustomVisualiserColours = colours;
        OnPropertyChanged(nameof(CanAddCustomColour));
        OnPropertyChanged(nameof(CanRemoveCustomColour));
        player.RefreshVisualiserPalette();
    }
}
