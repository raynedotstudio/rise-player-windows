using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Windows.ApplicationModel;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Rise.App.Player;

/// <summary>A project the app is built on.</summary>
internal sealed record AboutCredit(string Name, string? Licence, string Url);

public sealed partial class SettingsAboutPage : UserControl
{
    private const string ReleasesUrl = "https://github.com/raynedotstudio/rise-player-windows/releases";

    private readonly string version;
    private readonly string architecture;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? copiedTimer;

    internal IReadOnlyList<AboutCredit> Credits { get; } = new AboutCredit[]
    {
        new("mpv", "GPL-2.0+", "https://github.com/mpv-player/mpv"),
        new("FFmpeg", null, "https://github.com/shinchiro/mpv-winbuild-cmake"),
        new("yt-dlp", "Unlicense", "https://github.com/yt-dlp/yt-dlp"),
        new("VLC", "GPL-2.0+", "https://github.com/videolan/vlc"),
        new("LRCLIB", null, "https://github.com/tranxuanthang/lrclib"),
        new("Unison", null, "https://docs.betterlyrics.org/unison"),
        new("MusicBrainz", null, "https://musicbrainz.org"),
        new("Cover Art Archive", null, "https://coverartarchive.org"),
        new("libimobiledevice", "LGPL-2.1", "https://libimobiledevice.org"),
        new("Windows App SDK", "MIT", "https://github.com/microsoft/WindowsAppSDK"),
        new("Windows Community Toolkit", "MIT", "https://github.com/CommunityToolkit/Windows"),
        new("TagLib#", "LGPL-2.1", "https://github.com/mono/taglib-sharp"),
    };

    public SettingsAboutPage()
    {
        InitializeComponent();
        var package = Package.Current;
        var number = package.Id.Version;
        version = $"{number.Major}.{number.Minor}.{number.Build}.{number.Revision}";
        AppName.Text = package.DisplayName;
        architecture = package.Id.Architecture.ToString().ToUpperInvariant();
        VersionText.Text = $"{Strings.Format("About_Version.Text", version)} ({architecture})";
        // Feedback goes through the GitHub extension, which may be turned off.
        Loaded += (_, _) => FeedbackCard.Visibility = ExtensionRegistry.Handles(ExtensionRegistry.FeedbackUriRequest).ToVisibility();
    }

    private void OnWhatsNewClick(object sender, RoutedEventArgs e) => Open(ReleasesUrl);

    private void OnFeedbackClick(object sender, RoutedEventArgs e) =>
        _ = ErrorDialog.Guard(XamlRoot, () => ExtensionRegistry.OpenLinkAsync(ExtensionRegistry.FeedbackUriRequest));

    private void OnLinkCardClick(object sender, RoutedEventArgs e) => Open((string)((FrameworkElement)sender).Tag);

    private void Open(string url) => _ = ErrorDialog.Guard(XamlRoot, async () => await Launcher.LaunchUriAsync(new Uri(url)));

    // What a bug report needs to say, and nothing that identifies the person sending it.
    private void OnCopyDetailsClick(object sender, RoutedEventArgs e)
    {
        var details = new DataPackage();
        details.SetText($"{AppName.Text} {version} ({architecture})\nWindows {Environment.OSVersion.Version}\n.NET {Environment.Version}");
        Clipboard.SetContent(details);

        // A tick for a moment, so it is clear something happened.
        CopyIcon.Glyph = "\uE73E";
        copiedTimer ??= DispatcherQueue.CreateTimer();
        copiedTimer.Interval = TimeSpan.FromSeconds(1.5);
        copiedTimer.IsRepeating = false;
        copiedTimer.Tick -= OnCopiedShown;
        copiedTimer.Tick += OnCopiedShown;
        copiedTimer.Start();
    }

    private void OnCopiedShown(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args) => CopyIcon.Glyph = "\uE8C8";

}
