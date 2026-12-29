using Rise.Library.Native;
using System;
using System.Collections.Generic;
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

    // What the look and playback settings pages change, beyond what is put back one by one.
    private static readonly string[] LookAndPlayback =
    [
        SettingKey.PlayerVolumeStep, SettingKey.PlayerSeekHoldSeconds, SettingKey.PlayerSpeedKeep,
        SettingKey.PlayerPreviousRestarts, SettingKey.PlayerQueueFolder, SettingKey.PlayerPauseMinimised,
        SettingKey.PlayerWheel, SettingKey.PlayerVideoClick, SettingKey.PlayerVideoDoubleClick, SettingKey.PlayerVideoFill, SettingKey.PlayerDiscStart,
        SettingKey.PlayerVideoHardware, SettingKey.PlayerTimeRemaining, SettingKey.PlayerSidebarLightDismiss,
        SettingKey.HubWindowGlazeEnabled, SettingKey.HubWindowGlazeOpacity, SettingKey.LookAnimations,
        SettingKey.LookTint, SettingKey.LookTintColour, SettingKey.LookAlbumTint, SettingKey.LookArtistTint, SettingKey.LookPlaylistTint,
        SettingKey.LookHeaderArt, SettingKey.LookVideoTint, SettingKey.LookSidebarTint, SettingKey.LookPopOutTint,
        SettingKey.LookCoverCorners, SettingKey.LookArtistShape, SettingKey.LookRowHeight, SettingKey.LookShadeRows,
        SettingKey.LookRowCovers, SettingKey.LookRowArtist, SettingKey.LookRowAlbum, SettingKey.LookRowGenre,
        SettingKey.LookRowYear, SettingKey.LookRowLength, SettingKey.LookServiceLogos, SettingKey.LookBarTint,
        SettingKey.LookBarWidth, SettingKey.LookPlayingCover, SettingKey.LookPlayingDetails, SettingKey.LookPlayingArtist,
        SettingKey.LookPlayingAlbum, SettingKey.LookGlow, SettingKey.LookShrinkWhenPaused, SettingKey.LookPlayingTint,
        SettingKey.LookSeekBar, SettingKey.LookActionSymbols, SettingKey.AppFont, SettingKey.WindowOnTop,
        SettingKey.WindowOpenAs, SettingKey.WindowSongInTitle, SettingKey.HubStartPage, SettingKey.HubPane,
        SettingKey.HubPlaylistsInPane, SettingKey.HubDoubleClickPlays, SettingKey.HubRememberViews,
        SettingKey.PopOutSize, SettingKey.PopOutPlace, SettingKey.PopOutOnTop, SettingKey.PopOutKeepControls, SettingKey.PopOutShade,
        SettingKey.PopOutTrackText, SettingKey.PopOutSeekBar, SettingKey.PopOutSkipButtons, SettingKey.PopOutShuffle,
        SettingKey.PopOutRepeat, SettingKey.PopOutLyrics, SettingKey.PopOutQueue,
        SettingKey.PlayerVisualiserFadeIn, SettingKey.PlayerVisualiserFadeOut, SettingKey.AppPerformance,
    ];

    /// <summary>Restores the appearance preferences to their defaults. The view applies the theme to its root.</summary>
    public void ResetAppearance()
    {
        var hadFont = PlayerSettingsStore.Instance.Choice(SettingKey.AppFont).Length > 0;
        PlayerSettingsStore.Instance.Reset(LookAndPlayback);
        if (hadFont) player.RequestRestart(Strings.Get("Settings_AppFont_Restart.Text"));
        Theme = ElementTheme.Default;
        settings.HubMaterial = PlayerSettingsStore.DefaultHubMaterial;
        VisualiserColourSource = "BuiltIn";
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
