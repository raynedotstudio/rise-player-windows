using System;
using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Windows.System;

namespace Rise.App.Player;

/// <summary>The "Show in iTunes Store" menu item of an Apple Music song, which opens the page that sells it in iTunes.</summary>
internal static class ITunesStore
{
    /// <summary>True for a song Apple Music streams; only those are known to the store by their id.</summary>
    internal static bool CanShow(string? path) => ITunesStoreLink.TryGetSong(path, out _, out _);

    internal static MenuFlyoutItem MenuItem(string path, IContentHubHost host) =>
        MenuIcons.Item(Strings.Get("Menu_ShowInITunesStore.Text"), Icons.OpenInNewWindow, () => Show(path, host));

    internal static void Show(string path, IContentHubHost host) => host.Run(async () =>
    {
        if (await StreamingShell.Client.StorePageAsync(path) is not { } page)
        {
            host.ShowStatusNotice(Strings.Get("ITunesStore_NotFound.Text"));
            return;
        }
        // Without iTunes, the same page opens in the browser.
        var browserPage = new UriBuilder(page) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
        await Launcher.LaunchUriAsync(new Uri(page), new LauncherOptions { FallbackUri = browserPage });
    });
}
