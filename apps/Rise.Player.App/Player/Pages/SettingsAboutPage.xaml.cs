using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Services;
using Rise.Library.Native;
using Windows.ApplicationModel;
using Windows.ApplicationModel.DataTransfer;

namespace Rise.App.Player;

/// <summary>A project the app is built on.</summary>
internal sealed record AboutCredit(string Name, string? Licence, string Url);

public sealed partial class SettingsAboutPage : UserControl
{
    // Narrower than this, the buttons go below the name.
    private const double WideHeader = 560;

    private readonly string shownVersion;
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
        new("Fluent UI System Icons", "MIT", "https://github.com/microsoft/fluentui-system-icons"),
        new("Windows App SDK", "MIT", "https://github.com/microsoft/WindowsAppSDK"),
        new("Windows Community Toolkit", "MIT", "https://github.com/CommunityToolkit/Windows"),
    };

    public SettingsAboutPage()
    {
        InitializeComponent();
        var package = Package.Current;
        var number = package.Id.Version;
#if DEBUG
        // A build that was never released. The .NET SDK puts the commit after the version.
        var built = typeof(SettingsAboutPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var commit = built[(built.IndexOf('+') + 1)..];
        shownVersion = $"{number.Major}.{number.Minor} Dev" + (commit.Length == 40 ? $" ({commit[..7]})" : "");
#else
        shownVersion = RiseVersions.Shown(AppIdentity.Version);
#endif
        AppName.Text = AppIdentity.Name;
        architecture = package.Id.Architecture.ToString().ToUpperInvariant();
        VersionText.Text = $"{Strings.Format("About_Version.Text", shownVersion)} ({architecture})";
        // Feedback goes through the GitHub extension, which may be turned off.
        Loaded += (_, _) => FeedbackButton.Visibility = ExtensionRegistry.Handles(ExtensionRegistry.FeedbackUriRequest).ToVisibility();
    }

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var isWide = e.NewSize.Width >= WideHeader;
        Grid.SetColumnSpan(AppDetails, isWide ? 1 : 2);
        Grid.SetColumn(HeaderButtons, isWide ? 2 : 0);
        Grid.SetColumnSpan(HeaderButtons, isWide ? 1 : 3);
        Grid.SetRow(HeaderButtons, isWide ? 0 : 1);
        HeaderButtons.Margin = new Thickness(0, isWide ? 0 : 16, 0, 0);
    }

    private void OnFeedbackClick(object sender, RoutedEventArgs e) =>
        _ = ErrorDialog.Guard(XamlRoot, () => ExtensionRegistry.OpenLinkAsync(ExtensionRegistry.FeedbackUriRequest));

    private void OnLinkClick(object sender, RoutedEventArgs e)
    {
        var address = (string)((FrameworkElement)sender).Tag;
        // Windows handles other messages while it opens a link, which can bring WinUI down in the middle of a click.
        DispatcherQueue.TryEnqueue(() => RiseDesktop.OpenLink(address));
    }

    // What a bug report needs to say, and nothing that identifies the person sending it.
    private void OnCopyDetailsClick(object sender, RoutedEventArgs e)
    {
        _ = ShareService.CopyTextAsync($"{AppName.Text} {shownVersion} ({AppIdentity.Version}, {architecture})\nCore {RiseVersions.Shown(RiseCoreFiles.Running)}\nWindows {Environment.OSVersion.Version}\n.NET {Environment.Version}");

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
