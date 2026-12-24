using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;

namespace Rise.App.Player.Services;

// The persisted preferences the settings pages and view models read and write. Lets them be tested without the app's local settings store.
internal interface IPlayerSettings
{
    int MinCrossfadeSeconds { get; }
    int MaxCrossfadeSeconds { get; }

    bool CrossfadeEnabled { get; set; }
    int CrossfadeSeconds { get; set; }
    /// <summary>Whether local songs are all played at about the same loudness.</summary>
    bool SmartVolume { get; set; }
    int SeekBackSeconds { get; set; }
    int SeekForwardSeconds { get; set; }
    bool EmbedExternalSubtitles { get; set; }
    string AudioDevice { get; set; }
    string CdRipFormat { get; set; }
    int CdRipBitrate { get; set; }
    bool StreamingEnabled { get; set; }
    string StreamQuality { get; set; }
    bool BrowserCookies { get; set; }
    bool SmartQueue { get; set; }
    /// <summary>The queue panel's tabs in the order the user keeps them.</summary>
    IReadOnlyList<QueueTab> QueueTabs { get; set; }
    bool FusedLibrary { get; set; }
    SubtitleStyle SubtitleStyle { get; set; }
    ElementTheme Theme { get; set; }
    string VisualiserColourSource { get; set; }
    (bool ShowMenu, bool ShowProperties, bool ShowConvert) AmmContextMenu { get; set; }
    List<string> CustomVisualiserColours { get; set; }
    string Language { get; }
    bool AdaptiveAppTheme { get; set; }
    string AccentColour { get; set; }
    bool AnimatedArt { get; set; }
    bool ArtistInfo { get; set; }
    bool AlbumInfo { get; set; }
    bool CacheAlbumArt { get; set; }
    bool CacheArtistArt { get; set; }
    bool CacheVideoThumbnails { get; set; }
    int ControlsDismissSeconds { get; set; }
    bool ControlsShowWhenPaused { get; set; }
    string HubMaterial { get; set; }
    bool InternetArtistArt { get; set; }
    bool NoticeAtBottom { get; set; }
    int NoticeTimeoutSeconds { get; set; }
    bool PlaybackPositionHistory { get; set; }
    bool ShowRecentMedia { get; set; }
    bool SimilarArtists { get; set; }
    bool StartInContentHub { get; set; }
    int VolumeBoostPercent { get; set; }
    bool WindowGlazeEnabled { get; set; }
    int WindowGlazeOpacity { get; set; }
    int AcrylicOpacity { get; set; }
    string AutoResize { get; set; }
    (string AudioLanguages, string SubtitleLanguages) PreferredTrackLanguages { get; set; }
    List<SidebarSection> SidebarLayout { get; set; }

    void NotifyInternetArtistArtChanged();
    void SaveLanguage(string tag);
    void SaveCustomVisualiserColours(IEnumerable<string> colours);
    void SaveAmmContextMenu(bool showMenu, bool showProperties, bool showConvert);
    event Action<ElementTheme>? AppThemeChanged;
    event Action<bool>? NoticePositionChanged;
    event Action? SidebarLayoutChanged;
    event Action? InternetArtistArtChanged;
    event Action? WindowGlazeChanged;
    event Action<string>? HubMaterialChanged;
    event Action<bool>? AdaptiveAppThemeChanged;
}
