using Microsoft.UI.Xaml.Controls;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;

namespace Rise.App.Player;

/// <summary>The "Copy embed code" menu item: the HTML that shows an Apple Music item on a web page.</summary>
internal static class EmbedCode
{
    /// <summary>True for a song, album, playlist, station or music video on Apple Music. An artist cannot be embedded.</summary>
    internal static bool CanCopy(string? path) => path is not null &&
        (MediaSource.IsAppleMusic(path) || AppleMusicTrackUri.TryGetStationId(path, out _) ||
         AppleMusicLink.TryParse(path, out var link) && link.Kind != AppleMusicLinkKind.Artist);

    /// <param name="ofAlbum">The path is that of a song which stands for its album.</param>
    internal static MenuFlyoutItem MenuItem(string path, bool ofAlbum, IContentHubHost host) =>
        MenuIcons.Item(Strings.Get("Menu_CopyEmbedCode"), Icons.Code, () => Copy(path, ofAlbum, host));

    internal static void Copy(string path, bool ofAlbum, IContentHubHost host) => host.Run(async () =>
    {
        if (await StreamingShell.Client.EmbedCodeAsync(path, ofAlbum) is not { } code)
        {
            host.ShowStatusNotice(Strings.Get("EmbedCode_NotFound"));
            return;
        }
        if (await ShareService.CopyTextAsync(code)) host.ShowStatusNotice(Strings.Get("EmbedCode_Copied"), Icons.Code);
    });
}
