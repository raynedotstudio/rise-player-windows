using System;
using System.Threading;
using System.Threading.Tasks;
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
        if (await FindPageAsync(path) is not { } page)
        {
            host.ShowStatusNotice(Strings.Get("ITunesStore_NotFound.Text"));
            return;
        }
        // Without iTunes, the same page opens in the browser.
        var browserPage = new UriBuilder(page) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
        await Launcher.LaunchUriAsync(new Uri(page), new LauncherOptions { FallbackUri = browserPage });
    });

    private static async Task<string?> FindPageAsync(string path)
    {
        if (!ITunesStoreLink.TryGetSong(path, out var songId, out var linkStorefront)) return null;
        var session = StreamingSessionStore.Load(StreamingProvider.AppleMusic);
        if (AppleMusicLink.IsLibraryId(songId))
        {
            // The store knows only the catalog's ids, not those of the listener's library.
            if (!AppleMusicApi.IsUsable(session) || await AppleMusicLibrarySongs.FindCatalogIdAsync(session, songId) is not { } catalogId) return null;
            songId = catalogId;
        }
        var storefront = linkStorefront ?? AppleMusicApi.StorefrontOf(session);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var json = await StreamingProviderHttp.TryGetPublicJsonAsync($"{AppleMusicResolver.LookupEndpoint}?id={songId}&country={storefront}", timeout.Token);
        return json is null ? null : ITunesStoreLink.FromLookup(json, songId, storefront);
    }
}
