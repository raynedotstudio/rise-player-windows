using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Services;
using Rise.Library.Native;

namespace Rise.App.Player;

/// <summary>
/// Settings that go back to their defaults together. What belongs to the listener rather than to how the app is set up,
/// such as library folders, hidden songs, history and accounts, is in none of them.
/// </summary>
internal sealed record SettingsArea(HashSet<string> Keys, bool HasLyrics = false, bool HasSound = false)
{
    private static readonly Dictionary<SettingsGroup, string[]> GroupKeys = new()
    {
        [SettingsGroup.Notifications] = [SettingKey.PlayerNoticeAtBottom, SettingKey.PlayerNoticeTimeoutSeconds, SettingKey.LibraryReadingNotice],
        [SettingsGroup.Colours] =
        [
            SettingKey.LookTint, SettingKey.LookTintColour, SettingKey.LookHeaderArt, SettingKey.HubWindowGlazeEnabled, SettingKey.HubWindowGlazeOpacity,
            SettingKey.LookAlbumTint, SettingKey.LookArtistTint, SettingKey.LookPlaylistTint, SettingKey.LookPlayingTint, SettingKey.LookBarTint,
            SettingKey.LookVideoTint, SettingKey.LookSidebarTint, SettingKey.LookPopOutTint,
        ],
        [SettingsGroup.LibraryLook] =
        [
            SettingKey.LookCoverCorners, SettingKey.LookArtistShape, SettingKey.LookServiceLogos, SettingKey.LookRowHeight, SettingKey.LookShadeRows,
            SettingKey.LookRowCovers, SettingKey.LookRowArtist, SettingKey.LookRowAlbum, SettingKey.LookRowGenre, SettingKey.LookRowYear,
            SettingKey.LookRowLength, SettingKey.HubDoubleClickPlays, SettingKey.HubRememberViews,
        ],
        [SettingsGroup.Sidebar] = [SettingKey.HubPane, SettingKey.HubPlaylistsInPane, SettingKey.PlayerSidebarLayout],
        [SettingsGroup.NowPlaying] =
        [
            SettingKey.LookPlayingCover, SettingKey.LookPlayingDetails, SettingKey.LookPlayingArtist, SettingKey.LookPlayingAlbum, SettingKey.LookGlow,
            SettingKey.LookShrinkWhenPaused,
            SettingKey.PlayerControlsShowWhenPaused, SettingKey.PlayerControlsDismissSeconds, SettingKey.LookSeekBar, SettingKey.PlayerTimeRemaining,
            SettingKey.LookBarWidth, SettingKey.PlayerSidebarLightDismiss,
        ],
        [SettingsGroup.Visualiser] =
        [
            SettingKey.PlayerVisualiserMode, SettingKey.PlayerVisualisation, SettingKey.PlayerVisualiserColourSource,
            SettingKey.PlayerCustomVisualiserColours, SettingKey.PlayerVisualiserTweaks,
        ],
        [SettingsGroup.PopOut] =
        [
            SettingKey.PopOutSize, SettingKey.PopOutPlace, SettingKey.PopOutOnTop, SettingKey.PopOutKeepControls, SettingKey.PopOutShade,
            SettingKey.PopOutTrackText, SettingKey.PopOutSeekBar, SettingKey.PopOutSkipButtons, SettingKey.PopOutShuffle, SettingKey.PopOutRepeat,
            SettingKey.PopOutLyrics, SettingKey.PopOutQueue,
        ],
        // The lyrics extension keeps the rest.
        [SettingsGroup.Lyrics] = [SettingKey.LyricsInternetFallback, SettingKey.LyricsLrclib, SettingKey.LyricsUnison, SettingKey.LyricsEmbedFound],
        [SettingsGroup.Behaviour] =
        [
            SettingKey.PlayerSeekBackSeconds, SettingKey.PlayerSeekForwardSeconds, SettingKey.PlayerSeekHoldSeconds, SettingKey.PlayerPreviousRestarts,
            SettingKey.PlayerWheel, SettingKey.PlayerVolumeStep,
            SettingKey.PlayerSpeedKeep, SettingKey.PlayerPauseMinimised,
        ],
        [SettingsGroup.OnlineInfo] =
        [
            SettingKey.InternetArtistArt, SettingKey.LibraryAnimatedArt, SettingKey.InternetArtistInfo, SettingKey.InternetAlbumInfo,
            SettingKey.InternetSimilarArtists,
        ],
        [SettingsGroup.Storage] = [SettingKey.LibraryCacheAlbumArt, SettingKey.LibraryCacheArtistArt, SettingKey.LibraryCacheVideoThumbnails],
        [SettingsGroup.Controls] =
        [
            SettingKey.PlayerTransportPreset, SettingKey.PlayerTransportLayout, SettingKey.PlayerTimeOnSeekBar, SettingKey.PlayerShuffleRepeatInQueue,
        ],
        [SettingsGroup.Subtitles] =
        [
            SettingKey.SubtitleFontSize, SettingKey.SubtitleTextColour, SettingKey.SubtitleOutline, SettingKey.SubtitleOutlineColour,
            SettingKey.SubtitleOutlineSize, SettingKey.SubtitleShadowDepth, SettingKey.SubtitleBackground, SettingKey.SubtitleBackgroundColour,
            SettingKey.SubtitleBackgroundOpacity, SettingKey.SubtitleBottomMargin, SettingKey.SubtitlePadding, SettingKey.SubtitleCornerRadius,
            SettingKey.SubtitleBlurRadius, SettingKey.SubtitleFontFamily,
        ],
        [SettingsGroup.Shortcuts] = [SettingKey.PlayerShortcutPreset, SettingKey.PlayerShortcuts],
    };

    // What is on a page itself, and the groups its cards open.
    private static readonly Dictionary<SettingsPage, (string[] Keys, SettingsGroup[] Groups)> Pages = new()
    {
        [SettingsPage.General] = (
            [
                SettingKey.PlayerStartInContentHub, SettingKey.HubStartPage, SettingKey.WindowOpenAs, SettingKey.AppCheckForUpdates,
                SettingKey.AppPerformance, SettingKey.WindowOnTop, SettingKey.WindowSongInTitle, SettingKey.PrivacyShowRecentMedia,
                SettingKey.PrivacyRecentCount, SettingKey.PrivacyPlaybackPositionHistory, SettingKey.PlayerResumeAuto,
            ],
            [SettingsGroup.Notifications]),
        [SettingsPage.Appearance] = (
            [
                SettingKey.AppTheme, SettingKey.PlayerAdaptiveAppTheme, SettingKey.PlayerAccentColour, SettingKey.HubMaterial,
                SettingKey.HubAcrylicOpacity, SettingKey.AppFont, SettingKey.LookAnimations,
            ],
            [SettingsGroup.Colours, SettingsGroup.Sidebar]),
        [SettingsPage.Library] = (
            [
                SettingKey.CdRipFormat, SettingKey.CdRipBitrate, SettingKey.AmmShowContextMenu, SettingKey.AmmShowProperties, SettingKey.AmmShowConvert,
            ],
            [SettingsGroup.LibraryLook, SettingsGroup.OnlineInfo, SettingsGroup.Storage]),
        [SettingsPage.Streaming] = (
            [
                SettingKey.StreamingFirstService, SettingKey.PlayerStreamEnabled, SettingKey.PlayerStreamQuality, SettingKey.PlayerStreamBrowserCookies,
            ],
            []),
        [SettingsPage.Player] = (
            [SettingKey.PlayerStreamSmartQueue, SettingKey.PlayerQueueFolder],
            [
                SettingsGroup.NowPlaying, SettingsGroup.Visualiser, SettingsGroup.Controls, SettingsGroup.Lyrics, SettingsGroup.PopOut,
                SettingsGroup.Shortcuts, SettingsGroup.Behaviour,
            ]),
        [SettingsPage.Sound] = (
            [
                SettingKey.PlayerAudioDevice, SettingKey.PlayerCrossfadeEnabled, SettingKey.PlayerCrossfadeSeconds, SettingKey.PlayerSmartVolume,
                SettingKey.PlayerVolumeBoostPercent,
            ],
            []),
        [SettingsPage.Video] = (
            [
                SettingKey.PlayerVideoAutoResize, SettingKey.PlayerVideoFill, SettingKey.PlayerVideoHardware, SettingKey.PlayerDiscStart,
                SettingKey.PlayerTracksPreferredAudio, SettingKey.PlayerTracksPreferredSubtitles, SettingKey.PlayerSubtitlesEmbedExternal,
                SettingKey.PlayerVideoClick, SettingKey.PlayerVideoDoubleClick, SettingKey.LookActionSymbols,
            ],
            [SettingsGroup.Subtitles]),
    };

    internal static SettingsArea Of(SettingsGroup group) => new(GroupKeys[group].ToHashSet(), HasLyrics: group == SettingsGroup.Lyrics);

    internal static SettingsArea Of(SettingsPage page)
    {
        var (keys, groups) = Pages[page];
        return new([.. keys, .. groups.SelectMany(group => GroupKeys[group])], groups.Contains(SettingsGroup.Lyrics), page == SettingsPage.Sound);
    }

    internal static SettingsArea Everything { get; } = new(Pages.Keys.SelectMany(page => Of(page).Keys).ToHashSet(), true, true);

    internal static bool IsOn(SettingsPage page) => Pages.ContainsKey(page);
}

/// <summary>Asks before settings are put back.</summary>
internal static class ResetPrompt
{
    /// <summary>
    /// Makes a button in a dialog's heading ask, then reset. Another dialog cannot open over the first, so it asks right there.
    /// </summary>
    internal static void Attach(Button button, string title, Func<Task> reset)
    {
        var name = Strings.Get("Settings_Reset_Tip");
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);

        var confirm = new Button
        {
            Content = Strings.Get("Settings_ResetConfirm.PrimaryButtonText"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        var cancel = new Button { Content = Strings.Get("Settings_ResetConfirm.CloseButtonText"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var buttons = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0), ColumnDefinitions = { new(), new() } };
        Grid.SetColumn(cancel, 1);
        buttons.Children.Add(confirm);
        buttons.Children.Add(cancel);
        var flyout = new Flyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
            Content = new StackPanel
            {
                Width = 280,
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = Strings.Format("Settings_Reset_AskGroup", title), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = Strings.Get("Settings_Reset_WarnGroup"), TextWrapping = TextWrapping.Wrap },
                    buttons,
                },
            },
        };
        flyout.Opened += (_, _) => cancel.Focus(FocusState.Programmatic);
        cancel.Click += (_, _) => flyout.Hide();
        confirm.Click += (_, _) =>
        {
            flyout.Hide();
            _ = ErrorDialog.Guard(null, reset);
        };
        button.Flyout = flyout;
    }

    internal static async Task<bool> AskAsync(XamlRoot root, string title, string warning)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Strings.Get("Settings_ResetConfirm.PrimaryButtonText"),
            CloseButtonText = Strings.Get("Settings_ResetConfirm.CloseButtonText"),
            DefaultButton = ContentDialogButton.Close,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AcrylicBackgroundFillColorDefaultBrush"],
            XamlRoot = root,
        };
        return await dialog.ShowInAppThemeAsync() == ContentDialogResult.Primary;
    }
}
