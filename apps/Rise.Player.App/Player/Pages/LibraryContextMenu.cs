using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rise.App.Player.Controls;
using Rise.App.Player.Extensions;
using Rise.App.Player.Hub;
using Rise.App.Player.Services;
using Rise.App.Player.ViewModels;
using Rise.Library;
using Rise.Library.Native;
using Windows.Foundation;

namespace Rise.App.Player;

// Right-click menus for songs, albums and artists in the library hub grids and lists and on the detail pages.
public static class LibraryContextMenu
{
    // Shows the menu for the item under the pointer. The item's container carries the entry as its DataContext.
    // showAlbum and showArtist get the entry the menu was opened on, since only its path can name a streaming
    // service's album or artist; a null one leaves its item out.
    // Opening the menu marks the right tap handled. Left unhandled, a touch or pen press-and-hold goes on to click
    // the button under the finger, so holding a play button would open the menu and start playing as well.
    public static void Show(RightTappedRoutedEventArgs e, UIElement anchor, LibraryHubKind kind, IContentHubHost viewModel, Action<LibraryHubEntry>? showAlbum, Action<LibraryHubEntry>? showArtist, Action? removeFromRecent = null, params MenuFlyoutItemBase[] extraItems)
    {
        if (FindEntry(e.OriginalSource) is not { Paths.Count: > 0 } entry) return;
        e.Handled = true;
        var flyout = Build(entry, kind, viewModel, showAlbum, showArtist, anchor.XamlRoot, removeFromRecent, MediaActions.All);
        for (var i = 0; i < extraItems.Length; i++) flyout.Items.Insert(i, extraItems[i]);
        if (extraItems.Length > 0) flyout.Items.Insert(extraItems.Length, new MenuFlyoutSeparator());
        flyout.ShowAt(anchor, new FlyoutShowOptions { Position = e.GetPosition(anchor) });
    }

    // For an entry the caller already holds (a streaming card or song row). limit narrows what its media allows,
    // for items that can only be played and shared, such as an artist or a radio station.
    internal static void ShowEntry(LibraryHubEntry entry, UIElement anchor, Point position, LibraryHubKind kind, IContentHubHost viewModel, MediaActions limit, Action<LibraryHubEntry>? showAlbum, Action<LibraryHubEntry>? showArtist) =>
        Build(entry, kind, viewModel, showAlbum, showArtist, anchor.XamlRoot, removeFromRecent: null, limit)
            .ShowAt(anchor, new FlyoutShowOptions { Position = position });

    // For the streaming service's card or song row under the pointer, on any page that shows them. What its menu
    // offers follows from the kind of item it is (StreamingCardFactory.MenuTargetFor). Opening the menu marks the
    // right tap handled, for the reason Show gives.
    internal static void ShowStreamingItem(RightTappedRoutedEventArgs e, UIElement anchor, IContentHubHost viewModel, Action<LibraryHubEntry>? showAlbum, Action<LibraryHubEntry>? showArtist)
    {
        for (var current = e.OriginalSource as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is not FrameworkElement { DataContext: { } data } || StreamingCardFactory.MenuTargetFor(data) is not { } target) continue;
            if (target.Entry.Paths.Count == 0) return;
            e.Handled = true;
            ShowEntry(target.Entry, anchor, e.GetPosition(anchor), target.Kind, viewModel, target.Limit, showAlbum, showArtist);
            return;
        }
    }

    public static LibraryHubEntry? FindEntry(object? source)
    {
        for (var current = source as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { DataContext: LibraryHubEntry entry }) return entry;
        }
        return null;
    }

    // Every item is offered only when the entry's media allows it (MediaSource.ActionsFor): a streamed or disc
    // item simply has fewer actions, with no special cases here. Show album and Show artist also need a page to
    // open (MediaSource.HasDetailsPage), the same rule the player's own menus follow.
    private static MenuFlyout Build(LibraryHubEntry entry, LibraryHubKind kind, IContentHubHost viewModel, Action<LibraryHubEntry>? showAlbum, Action<LibraryHubEntry>? showArtist, XamlRoot xamlRoot, Action? removeFromRecent, MediaActions limit)
    {
        var flyout = new MenuFlyout();
        var actions = MediaSource.ActionsFor(entry.Paths) & limit;
        bool Allows(MediaActions action) => (actions & action) == action;
        var isVideo = kind == LibraryHubKind.Videos;
        var isSong = kind == LibraryHubKind.Songs;
        var isAlbum = kind == LibraryHubKind.Albums;
        var isArtist = kind == LibraryHubKind.Artists;
        var isSingle = isSong || isVideo;
        bool HasPage(string name) => Allows(MediaActions.Details) && MediaSource.HasDetailsPage(entry.Paths[0], name);

        if (Allows(MediaActions.Play))
        {
            flyout.Items.Add(Item(Strings.Get(isSingle ? "Menu_Play.Text" : "Menu_PlayAll.Text"), Icons.Play, () => viewModel.Run(() => viewModel.OpenAsync(entry.Paths, scanFolder: false))));
            if (isSong && entry.Elsewhere.Count > 0) flyout.Items.Add(PlayFromSubMenu(entry, viewModel));
            if (!isSingle) flyout.Items.Add(Item(Strings.Get("Menu_Shuffle.Text"), Icons.Shuffle, () => viewModel.Run(() => viewModel.OpenShuffledAsync(entry.Paths))));
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        if (Allows(MediaActions.Queue))
        {
            flyout.Items.Add(PlayNextItem(() => viewModel.EnqueuePaths(entry.Paths, playNext: true)));
            flyout.Items.Add(Allows(MediaActions.AddToPlaylist)
                ? AddToSubMenu(entry, viewModel)
                : Item(Strings.Get("Menu_AddToQueue.Text"), Icons.Queue, () => viewModel.EnqueuePaths(entry.Paths, playNext: false)));
        }
        if (isVideo)
        {
            // A video on this device shares its file; one that plays from the internet shares its public link.
            if (Allows(MediaActions.ShareFile))
                flyout.Items.Add(Item(Strings.Get("Menu_Share.Text"), Icons.Share, () => viewModel.Run(() => viewModel.ShareFilesAsync(entry.Paths.Take(1).ToList(), entry.Title))));
            else if (Allows(MediaActions.ShareLink) && MediaSource.PublicLinkFor(entry.Paths[0]) is { } link)
                flyout.Items.Add(Item(Strings.Get("Menu_ShareLink.Text"), Icons.Share, () => viewModel.Run(() => viewModel.ShareTextAsync(link, entry.Title))));
            if (EmbedCode.CanCopy(entry.Paths[0])) flyout.Items.Add(EmbedCode.MenuItem(entry.Paths[0], ofAlbum: false, viewModel));
        }
        else if ((actions & (MediaActions.ShareInfo | MediaActions.ShareLink | MediaActions.ShareFile)) != 0)
        {
            flyout.Items.Add(ShareSubMenu(entry, kind, viewModel, actions));
        }
        flyout.Items.Add(new MenuFlyoutSeparator());
        // An artist or station of a service can be played, but is not a list of songs.
        if (Allows(MediaActions.Queue)) SongTasteMenu.AddTo(flyout.Items, entry, viewModel);
        flyout.Items.Add(new MenuFlyoutSeparator());

        if (isSong && showAlbum is not null && HasPage(entry.Album))
            flyout.Items.Add(Item(Strings.Get("Menu_ShowAlbum.Text"), Icons.Album, () => showAlbum(entry)));
        if ((isSong || isAlbum) && showArtist is not null && HasPage(entry.Artist))
            flyout.Items.Add(Item(Strings.Get("Menu_ShowArtist.Text"), Icons.Artist, () => showArtist(entry)));
        if (isSong && ITunesStore.CanShow(entry.Paths[0])) flyout.Items.Add(ITunesStore.MenuItem(entry.Paths[0], viewModel));
        flyout.Items.Add(new MenuFlyoutSeparator());

        if (Allows(MediaActions.ShowInExplorer))
            flyout.Items.Add(Item(Strings.Get("Menu_ShowInFileExplorer.Text"), Icons.OpenFileLocation, () => viewModel.RevealInExplorer(entry.Paths[0])));
        // Properties come from RiseMM, so they are offered only while it is installed.
        if (isSingle && Allows(MediaActions.Properties) && viewModel.CanOpenProperties)
            flyout.Items.Add(Item(Strings.Get(isSong ? "Menu_SongProperties.Text" : "Menu_VideoProperties.Text"), Icons.Properties, () => viewModel.Run(() => viewModel.OpenPropertiesAsync(entry.Paths[0]))));
        if (isAlbum && Allows(MediaActions.Properties) && viewModel.CanOpenAlbumProperties)
            flyout.Items.Add(Item(Strings.Get("Menu_AlbumProperties.Text"), Icons.Properties, () => viewModel.Run(() => viewModel.OpenAlbumPropertiesAsync(entry.Paths))));
        if (isArtist && Allows(MediaActions.Details))
        {
            flyout.Items.Add(showArtist is not null
                ? Item(Strings.Get("Menu_ArtistInfo.Text"), Icons.Info, () => showArtist(entry))
                : Disabled(Strings.Get("Menu_ArtistInfo.Text"), Icons.Info));
            if (Allows(MediaActions.Properties)) flyout.Items.Add(Disabled(Strings.Get("Menu_ArtistProperties.Text"), Icons.Properties));
        }
        flyout.Items.Add(new MenuFlyoutSeparator());

        if (isSingle && Allows(MediaActions.FileTools)) flyout.Items.Add(MoreOptionsSubMenu(entry, viewModel));
        if (RemoveSubMenu(entry, actions, viewModel, xamlRoot, removeFromRecent) is { } remove) flyout.Items.Add(remove);
        RemoveRedundantSeparators(flyout);
        return flyout;
    }

    // A song that is in several places plays from the first of them unless another is chosen here.
    private static MenuFlyoutSubItem PlayFromSubMenu(LibraryHubEntry entry, IContentHubHost viewModel)
    {
        var menu = new MenuFlyoutSubItem { Text = Strings.Get("Menu_PlayFrom"), Icon = MenuIcons.Create(Icons.Source) };
        foreach (var path in entry.Paths.Concat(entry.Elsewhere))
        {
            var place = LibraryHubEntries.SourceOfPath(path);
            StreamingProvider? service = place switch
            {
                LibraryItemSource.AppleMusic => StreamingProvider.AppleMusic,
                LibraryItemSource.Spotify => StreamingProvider.Spotify,
                _ => null,
            };
            void Play() => viewModel.Run(() => viewModel.OpenAsync([path], scanFolder: false));
            menu.Items.Add(service is { } provider
                ? ServiceItem(StreamingProviderNames.Of(provider), StreamingLogos.For(provider), Play)
                : Item(LibraryGroups.SourceKey(place), Icons.Device, Play));
        }
        return menu;
    }

    // Drops separators that lead or end the menu or follow another separator, left where optional items were skipped.
    private static void RemoveRedundantSeparators(MenuFlyout flyout)
    {
        var items = flyout.Items;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is not MenuFlyoutSeparator) continue;
            if (i == 0 || i == items.Count - 1 || items[i - 1] is MenuFlyoutSeparator) items.RemoveAt(i);
        }
    }

    public static MenuFlyoutSubItem AddToSubMenu(LibraryHubEntry entry, IContentHubHost viewModel)
    {
        var addTo = new MenuFlyoutSubItem { Text = Strings.Get("Menu_AddTo.Text"), Icon = MenuIcons.Create(Icons.Add) };
        AddToItems(addTo.Items, entry, viewModel);
        return addTo;
    }

    // Queue, then (for what playlists can hold) every saved playlist and New playlist. Used by the Add to
    // submenu and the album page's Add to button.
    public static void AddToItems(IList<MenuFlyoutItemBase> items, LibraryHubEntry entry, IContentHubHost viewModel)
    {
        items.Add(Item(Strings.Get("Menu_Queue.Text"), Icons.Queue, () => viewModel.EnqueuePaths(entry.Paths, playNext: false)));
        if (!EntrySongs.CanKeep(entry.Paths)) return;
        items.Add(new MenuFlyoutSeparator());
        foreach (var playlist in viewModel.SavedPlaylists)
        {
            // These have an item of their own.
            if (PlaylistStore.Instance.IsFavourites(playlist)) continue;
            items.Add(Item(playlist.Name, Icons.Playlist, () => viewModel.Run(() => EntrySongs.AddToAsync(playlist, entry, viewModel))));
        }
        MenuFlyoutItem create = null!;
        create = Item(Strings.Get("Menu_NewPlaylist.Text"), Icons.Playlist, () => viewModel.Run(() => NewPlaylistDialog.CreateAsync(create.XamlRoot, viewModel, entry)));
        items.Add(create);
    }

    // Song, album and artist sharing: info text, file(s), and streaming service links.
    private static MenuFlyoutSubItem ShareSubMenu(LibraryHubEntry entry, LibraryHubKind kind, IContentHubHost viewModel, MediaActions actions)
    {
        var share = new MenuFlyoutSubItem { Text = Strings.Get("Menu_Share.Text"), Icon = MenuIcons.Create(Icons.Share) };
        AddShareItems(share.Items, entry, kind, viewModel, actions);
        return share;
    }

    // Shared by the library submenu and the artist/album page Share buttons.
    public static void AddShareItems(IList<MenuFlyoutItemBase> items, LibraryHubEntry entry, LibraryHubKind kind, IContentHubHost viewModel) =>
        AddShareItems(items, entry, kind, viewModel, MediaSource.ActionsFor(entry.Paths));

    private static void AddShareItems(IList<MenuFlyoutItemBase> items, LibraryHubEntry entry, LibraryHubKind kind, IContentHubHost viewModel, MediaActions actions)
    {
        var infoText = kind switch
        {
            LibraryHubKind.Albums => Strings.Format("Share_AlbumInfo.Text", entry.Title, entry.Artist),
            LibraryHubKind.Songs => Strings.Format("Share_SongInfo.Text", entry.Title, entry.Artist),
            _ => Strings.Format("Share_ArtistInfo.Text", entry.Title),
        };
        if ((actions & MediaActions.ShareInfo) != 0)
            items.Add(Item(Strings.Get("Menu_ShareInfo.Text"), null, () => viewModel.Run(() => viewModel.ShareTextAsync(infoText, entry.Title))));
        if ((actions & MediaActions.ShareFile) != 0)
        {
            if (kind == LibraryHubKind.Songs)
                items.Add(Item(Strings.Get("Menu_ShareFile.Text"), null, () => viewModel.Run(() => viewModel.ShareFilesAsync(entry.Paths.Take(1).ToList(), entry.Title))));
            else
                items.Add(Item(Strings.Get("Menu_ShareAllFiles.Text"), null, () => viewModel.Run(() => viewModel.ShareFilesAsync(entry.Paths, entry.Title))));
        }
        if ((actions & MediaActions.ShareLink) == 0) return;
        items.Add(new MenuFlyoutSeparator());

        // Share link > offers a link for each supported music service.
        var links = new MenuFlyoutSubItem { Text = Strings.Get("Menu_ShareLink.Text") };
        var online = RiseNetwork.IsOnline;
        links.IsEnabled = online;
        links.Items.Add(ServiceItem(Strings.Get("Menu_ShareAppleMusicLink.Text"), StreamingLogos.AppleMusic, () => viewModel.Run(() => ShareMusicLinkAsync(entry, kind, MusicLinkService.AppleMusic, viewModel))));
        links.Items.Add(ServiceItem(Strings.Get("Menu_ShareSpotifyLink.Text"), StreamingLogos.Spotify, () => viewModel.Run(() => ShareMusicLinkAsync(entry, kind, MusicLinkService.Spotify, viewModel))));
        links.Items.Add(ServiceItem(Strings.Get("Menu_ShareYouTubeMusicLink.Text"), StreamingLogos.YouTubeMusic, () => viewModel.Run(() => ShareMusicLinkAsync(entry, kind, MusicLinkService.YouTubeMusic, viewModel))));
        links.Items.Add(ServiceItem(Strings.Get("Menu_ShareDeezerLink.Text"), StreamingLogos.Deezer, () => viewModel.Run(() => ShareMusicLinkAsync(entry, kind, MusicLinkService.Deezer, viewModel))));
        items.Add(links);
        // An album of the library is found by any of its songs on Apple Music.
        if (kind != LibraryHubKind.Artists && entry.Paths.FirstOrDefault(EmbedCode.CanCopy) is { } embedded)
        {
            var embed = EmbedCode.MenuItem(embedded, ofAlbum: kind == LibraryHubKind.Albums, viewModel);
            embed.Icon = null;
            embed.IsEnabled = online;
            items.Add(embed);
        }
    }

    private static async Task ShareMusicLinkAsync(LibraryHubEntry entry, LibraryHubKind kind, MusicLinkService service, IContentHubHost viewModel)
    {
        var query = kind is LibraryHubKind.Albums or LibraryHubKind.Songs ? $"{entry.Title} {entry.Artist}".Trim() : entry.Title.Trim();
        string? url;
        var own = entry.Paths.Count > 0 ? MediaSource.PublicLinkFor(entry.Paths[0]) : null;
        // An Apple Music or Spotify item is its own link on its own service.
        if (own is not null &&
            (service == MusicLinkService.AppleMusic && AppleMusicLinkParser.IsAppleMusicUrl(own) ||
             service == MusicLinkService.Spotify && SpotifyLinkParser.IsSpotifyUrl(own)))
        {
            url = own;
        }
        else if (service == MusicLinkService.AppleMusic)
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
        else if (service == MusicLinkService.Deezer)
        {
            url = await StreamingShell.Client.DeezerPageAsync(kind switch
            {
                LibraryHubKind.Albums => DeezerItemKind.Album,
                LibraryHubKind.Artists => DeezerItemKind.Artist,
                _ => DeezerItemKind.Track,
            }, entry.Title, entry.Artist) ?? DeezerLinks.SearchPage(query);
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
        Deezer,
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

    // Hide keeps the files on disk and only removes them from the library. Delete sends them to the Recycle Bin after
    // confirmation. Null when the entry allows none of these.
    private static MenuFlyoutSubItem? RemoveSubMenu(LibraryHubEntry entry, MediaActions actions, IContentHubHost viewModel, XamlRoot xamlRoot, Action? removeFromRecent)
    {
        var remove = new MenuFlyoutSubItem { Text = Strings.Get("Menu_Remove.Text"), Icon = MenuIcons.Create(Icons.Delete) };
        if (removeFromRecent is not null)
        {
            remove.Items.Add(Item(Strings.Get("Menu_RemoveFromRecent.Text"), "\uE74D", removeFromRecent));
            remove.Items.Add(new MenuFlyoutSeparator());
        }
        if ((actions & MediaActions.HideFromLibrary) != 0)
            remove.Items.Add(Item(Strings.Get("Menu_HideFromLibrary.Text"), "\uED1A", () => viewModel.HideFiles(entry.Paths)));
        if ((actions & MediaActions.Delete) != 0)
            remove.Items.Add(Item(Strings.Get("Menu_DeleteFiles.Text"), "\uE74D", () => viewModel.Run(() => ConfirmAndDeleteAsync(entry, viewModel, xamlRoot))));
        if (remove.Items.Count > 0 && remove.Items[^1] is MenuFlyoutSeparator) remove.Items.RemoveAt(remove.Items.Count - 1);
        return remove.Items.Count == 0 ? null : remove;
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
        if (await confirm.ShowInAppThemeAsync() != ContentDialogResult.Primary) return;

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
        if (await permanent.ShowInAppThemeAsync() != ContentDialogResult.Primary) return;
        await viewModel.DeletePermanentlyAsync(blocked);
    }

    private static MenuFlyoutItem Item(string text, string? glyph, Action onClick) => MenuIcons.Item(text, glyph, onClick);

    // A menu item for a music service, shown with the service's logo.
    private static MenuFlyoutItem ServiceItem(string text, string logo, Action onClick)
    {
        var item = Item(text, null, onClick);
        item.Icon = ServiceIcons.FromLogo(logo);
        return item;
    }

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
