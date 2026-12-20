using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Extensions;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.Library;
using Windows.Foundation;

namespace Rise.App.Player;

// Right-click menus for songs, albums and artists in the library hub grids and lists and on the detail pages.
public static class LibraryContextMenu
{
    // Shows the menu for the item under the pointer. The item's container carries the entry as its DataContext.
    public static void Show(object? originalSource, UIElement anchor, Point position, LibraryHubKind kind, IContentHubHost viewModel, Action<string>? showAlbum, Action<string>? showArtist, Action? removeFromRecent = null, params MenuFlyoutItemBase[] extraItems)
    {
        if (FindEntry(originalSource) is not { } entry) return;
        var flyout = Build(entry, kind, viewModel, showAlbum, showArtist, anchor.XamlRoot, removeFromRecent);
        for (var i = 0; i < extraItems.Length; i++) flyout.Items.Insert(i, extraItems[i]);
        if (extraItems.Length > 0) flyout.Items.Insert(extraItems.Length, new MenuFlyoutSeparator());
        flyout.ShowAt(anchor, new FlyoutShowOptions { Position = position });
    }

    public static LibraryHubEntry? FindEntry(object? source)
    {
        for (var current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { DataContext: LibraryHubEntry entry }) return entry;
        }
        return null;
    }

    private static MenuFlyout Build(LibraryHubEntry entry, LibraryHubKind kind, IContentHubHost viewModel, Action<string>? showAlbum, Action<string>? showArtist, XamlRoot xamlRoot, Action? removeFromRecent)
    {
        var flyout = new MenuFlyout();
        var isVideo = kind == LibraryHubKind.Videos;
        var isSong = kind == LibraryHubKind.Songs;
        var isAlbum = kind == LibraryHubKind.Albums;
        var isArtist = kind == LibraryHubKind.Artists;

        // Optical disc tracks only support playback and queue actions; they are not files on disk.
        if (entry.Paths.Count > 0 && MediaSource.IsDisc(entry.Paths[0]))
        {
            flyout.Items.Add(Item(Strings.Get(isSong || isVideo ? "Menu_Play.Text" : "Menu_PlayAll.Text"), Icons.Play,
                () => viewModel.Run(() => viewModel.OpenAsync(entry.Paths, scanFolder: false))));
            flyout.Items.Add(PlayNextItem(() => viewModel.EnqueuePaths(entry.Paths, playNext: true)));
            if (isSong && showArtist is not null)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
                flyout.Items.Add(Item(Strings.Get("Menu_ShowArtist.Text"), Icons.Artist, () => showArtist(entry.Artist)));
            }
            return flyout;
        }

        flyout.Items.Add(Item(Strings.Get(isSong || isVideo ? "Menu_Play.Text" : "Menu_PlayAll.Text"), Icons.Play, () => viewModel.Run(() => viewModel.OpenAsync(entry.Paths, scanFolder: false))));
        if (!isSong && !isVideo) flyout.Items.Add(Item(Strings.Get("Menu_Shuffle.Text"), Icons.Shuffle, () => viewModel.Run(() => viewModel.OpenShuffledAsync(entry.Paths))));
        flyout.Items.Add(new MenuFlyoutSeparator());

        flyout.Items.Add(PlayNextItem(() => viewModel.EnqueuePaths(entry.Paths, playNext: true)));
        flyout.Items.Add(AddToSubMenu(entry.Title, entry.Paths, viewModel));
        if (isVideo) flyout.Items.Add(Item(Strings.Get("Menu_Share.Text"), Icons.Share, () => viewModel.Run(() => viewModel.ShareFilesAsync(entry.Paths.Take(1).ToList(), entry.Title))));
        else flyout.Items.Add(ShareSubMenu(entry, kind, viewModel));
        flyout.Items.Add(new MenuFlyoutSeparator());

        if (isSong)
        {
            if (showAlbum is not null) flyout.Items.Add(Item(Strings.Get("Menu_ShowAlbum.Text"), Icons.Album, () => showAlbum(entry.Album)));
            if (showArtist is not null) flyout.Items.Add(Item(Strings.Get("Menu_ShowArtist.Text"), Icons.Artist, () => showArtist(entry.Artist)));
            flyout.Items.Add(new MenuFlyoutSeparator());
        }
        else if (isAlbum)
        {
            if (showArtist is not null) flyout.Items.Add(Item(Strings.Get("Menu_ShowArtist.Text"), Icons.Artist, () => showArtist(entry.Artist)));
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        flyout.Items.Add(Item(Strings.Get("Menu_ShowInFileExplorer.Text"), Icons.OpenFileLocation, () => viewModel.RevealInExplorer(entry.Paths[0])));
        if (isSong || isVideo)
        {
            // Only offered when RiseMM is installed, since it provides the properties window.
            if (viewModel.CanOpenProperties)
                flyout.Items.Add(Item(Strings.Get(isSong ? "Menu_SongProperties.Text" : "Menu_VideoProperties.Text"), Icons.Properties, () => viewModel.Run(() => viewModel.OpenPropertiesAsync(entry.Paths[0]))));
        }
        else if (isAlbum) flyout.Items.Add(Disabled(Strings.Get("Menu_AlbumProperties.Text"), Icons.Properties));
        else if (showArtist is not null) flyout.Items.Add(Item(Strings.Get("Menu_ArtistInfo.Text"), Icons.Info, () => showArtist(entry.Title)));
        else flyout.Items.Add(Disabled(Strings.Get("Menu_ArtistInfo.Text"), Icons.Info));

        if (isArtist) flyout.Items.Add(Disabled(Strings.Get("Menu_ArtistProperties.Text"), Icons.Properties));
        flyout.Items.Add(new MenuFlyoutSeparator());
        if (isSong || isVideo) flyout.Items.Add(MoreOptionsSubMenu(entry, viewModel));
        flyout.Items.Add(RemoveSubMenu(entry, viewModel, xamlRoot, removeFromRecent));
        RemoveRedundantSeparators(flyout);
        return flyout;
    }

    // Drops separators that lead the menu or follow another separator, which can happen when optional items are skipped.
    private static void RemoveRedundantSeparators(MenuFlyout flyout)
    {
        var items = flyout.Items;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is not MenuFlyoutSeparator) continue;
            if (i == 0 || items[i - 1] is MenuFlyoutSeparator) items.RemoveAt(i);
        }
    }

    public static MenuFlyoutSubItem AddToSubMenu(string title, IReadOnlyList<string> paths, IContentHubHost viewModel)
    {
        var addTo = new MenuFlyoutSubItem { Text = Strings.Get("Menu_AddTo.Text"), Icon = MenuIcons.Create(Icons.Add) };
        AddToItems(addTo.Items, title, paths, viewModel);
        return addTo;
    }

    // Queue, then every saved playlist, then New playlist. Used by the Add to submenu and the album page's Add to button.
    public static void AddToItems(IList<MenuFlyoutItemBase> items, string title, IReadOnlyList<string> paths, IContentHubHost viewModel)
    {
        items.Add(Item(Strings.Get("Menu_Queue.Text"), Icons.Queue, () => viewModel.EnqueuePaths(paths, playNext: false)));
        items.Add(new MenuFlyoutSeparator());
        foreach (var playlist in viewModel.SavedPlaylists)
        {
            items.Add(Item(playlist.Name, Icons.Playlist, () => viewModel.Run(() => viewModel.AddPathsToPlaylistAsync(playlist, paths))));
        }
        items.Add(Item(Strings.Get("Menu_NewPlaylist.Text"), Icons.Playlist, () => viewModel.Run(() => viewModel.CreatePlaylistAsync(title, paths))));
    }

    // Song, album and artist sharing: info text, file(s), and streaming service links.
    private static MenuFlyoutSubItem ShareSubMenu(LibraryHubEntry entry, LibraryHubKind kind, IContentHubHost viewModel)
    {
        var share = new MenuFlyoutSubItem { Text = Strings.Get("Menu_Share.Text"), Icon = MenuIcons.Create(Icons.Share) };
        AddShareItems(share.Items, entry, kind, viewModel);
        return share;
    }

    // Shared by the library submenu and the artist/album page Share buttons.
    public static void AddShareItems(IList<MenuFlyoutItemBase> items, LibraryHubEntry entry, LibraryHubKind kind, IContentHubHost viewModel)
    {
        var infoText = kind switch
        {
            LibraryHubKind.Albums => Strings.Format("Share_AlbumInfo.Text", entry.Title, entry.Artist),
            LibraryHubKind.Songs => Strings.Format("Share_SongInfo.Text", entry.Title, entry.Artist),
            _ => Strings.Format("Share_ArtistInfo.Text", entry.Title),
        };
        items.Add(Item(Strings.Get("Menu_ShareInfo.Text"), null, () => viewModel.Run(() => viewModel.ShareTextAsync(infoText, entry.Title))));
        if (kind == LibraryHubKind.Songs)
            items.Add(Item(Strings.Get("Menu_ShareFile.Text"), null, () => viewModel.Run(() => viewModel.ShareFilesAsync(entry.Paths.Take(1).ToList(), entry.Title))));
        else
            items.Add(Item(Strings.Get("Menu_ShareAllFiles.Text"), null, () => viewModel.Run(() => viewModel.ShareFilesAsync(entry.Paths, entry.Title))));
        items.Add(new MenuFlyoutSeparator());

        // Share link > offers a link for each supported music service.
        var links = new MenuFlyoutSubItem { Text = Strings.Get("Menu_ShareLink.Text") };
        var online = NetworkStatus.HasInternetAccess();
        links.IsEnabled = online;
        links.Items.Add(Item(Strings.Get("Menu_ShareAppleMusicLink.Text"), null, () => viewModel.Run(() => ShareMusicLinkAsync(entry, kind, MusicLinkService.AppleMusic, viewModel))));
        links.Items.Add(Item(Strings.Get("Menu_ShareSpotifyLink.Text"), null, () => viewModel.Run(() => ShareMusicLinkAsync(entry, kind, MusicLinkService.Spotify, viewModel))));
        links.Items.Add(Item(Strings.Get("Menu_ShareYouTubeMusicLink.Text"), null, () => viewModel.Run(() => ShareMusicLinkAsync(entry, kind, MusicLinkService.YouTubeMusic, viewModel))));
        items.Add(links);
    }

    private static async Task ShareMusicLinkAsync(LibraryHubEntry entry, LibraryHubKind kind, MusicLinkService service, IContentHubHost viewModel)
    {
        var query = kind is LibraryHubKind.Albums or LibraryHubKind.Songs ? $"{entry.Title} {entry.Artist}".Trim() : entry.Title.Trim();
        string? url;
        if (service == MusicLinkService.AppleMusic)
        {
            url = kind switch
            {
                LibraryHubKind.Albums => await viewModel.FindAppleMusicAlbumUrlAsync(entry.Title, entry.Artist),
                LibraryHubKind.Artists => await viewModel.FindAppleMusicArtistUrlAsync(entry.Title),
                _ => null,
            };
            // Fall back to Apple Music search when no exact artist or album page was found.
            url ??= $"https://music.apple.com/us/search?term={Uri.EscapeDataString(query)}";
        }
        else if (service == MusicLinkService.Spotify)
        {
            url = $"https://open.spotify.com/search/{Uri.EscapeDataString(query)}";
        }
        else
        {
            url = $"https://music.youtube.com/search?q={Uri.EscapeDataString(query)}";
        }
        await viewModel.ShareTextAsync(url, entry.Title);
    }

    private enum MusicLinkService
    {
        AppleMusic,
        Spotify,
        YouTubeMusic,
    }

    // Single-file actions that the library menu shares with the Explorer shell menu.
    private static MenuFlyoutSubItem MoreOptionsSubMenu(LibraryHubEntry entry, IContentHubHost viewModel)
    {
        var more = new MenuFlyoutSubItem { Text = Strings.Get("Menu_ShowMoreOptions.Text"), Icon = MenuIcons.Create(Icons.Options) };
        more.Items.Add(Item(Strings.Get("Menu_Open_With.Text"), Icons.OpenWith, () => viewModel.OpenWithDialog(entry.Paths[0])));
        if (viewModel.CanOpenProperties)
            more.Items.Add(Item(Strings.Get("Menu_Convert.Text"), "\uE8AB", () => viewModel.OpenConvert(entry.Paths[0])));
        return more;
    }

    // Hide keeps the files on disk and only removes them from the library. Delete sends them to the Recycle Bin after confirmation.
    private static MenuFlyoutSubItem RemoveSubMenu(LibraryHubEntry entry, IContentHubHost viewModel, XamlRoot xamlRoot, Action? removeFromRecent)
    {
        var remove = new MenuFlyoutSubItem { Text = Strings.Get("Menu_Remove.Text"), Icon = MenuIcons.Create(Icons.Delete) };
        if (removeFromRecent is not null)
        {
            remove.Items.Add(Item(Strings.Get("Menu_RemoveFromRecent.Text"), "\uE74D", removeFromRecent));
            remove.Items.Add(new MenuFlyoutSeparator());
        }
        remove.Items.Add(Item(Strings.Get("Menu_HideFromLibrary.Text"), "\uED1A", () => viewModel.HideFiles(entry.Paths)));
        remove.Items.Add(Item(Strings.Get("Menu_DeleteFiles.Text"), "\uE74D", () => viewModel.Run(() => ConfirmAndDeleteAsync(entry, viewModel, xamlRoot))));
        return remove;
    }

    private static async Task ConfirmAndDeleteAsync(LibraryHubEntry entry, IContentHubHost viewModel, XamlRoot xamlRoot)
    {
        var confirm = new ContentDialog
        {
            Title = Strings.Get("Delete_Confirm_Title.Text"),
            Content = Strings.Format("Delete_Confirm_Body.Text", entry.Paths.Count),
            PrimaryButtonText = Strings.Get("Delete_Confirm_Primary.Text"),
            CloseButtonText = Strings.Get("Delete_Confirm_Close.Text"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        var blocked = await viewModel.MoveFilesToBinAsync(entry.Paths);
        if (blocked.Count == 0) return;

        var permanent = new ContentDialog
        {
            Title = Strings.Get("Delete_Permanent_Title.Text"),
            Content = Strings.Format("Delete_Permanent_Body.Text", blocked.Count),
            PrimaryButtonText = Strings.Get("Delete_Permanent_Primary.Text"),
            CloseButtonText = Strings.Get("Delete_Confirm_Close.Text"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot,
        };
        if (await permanent.ShowAsync() != ContentDialogResult.Primary) return;
        await viewModel.DeletePermanentlyAsync(blocked);
    }

    private static MenuFlyoutItem Item(string text, string? glyph, Action onClick) => MenuIcons.Item(text, glyph, onClick);

    // Play next uses a glyph from the Media Player Fluent Icons font, so it is set on the icon.
    public static MenuFlyoutItem PlaylistItem(string text, string glyph, bool enabled, Action onClick)
    {
        var item = Item(text, glyph, onClick);
        item.IsEnabled = enabled;
        return item;
    }

    public static MenuFlyoutItem PlayNextItem(Action onClick) =>
        Item(Strings.Get("Menu_PlayNext.Text"), Icons.PlayNext, onClick);

    private static MenuFlyoutItem Disabled(string text, string glyph) =>
        new() { Text = text, Icon = MenuIcons.Create(glyph), IsEnabled = false };
}
